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
    /// "Auto markings" at road pieces and the cut edge line (ADR 106, markings at road pieces, stage E7): a give-way line, shark teeth or
    /// both across the side road's lanes coming in, a broken edge line across the mouth on the profile's own edge line (which the piece
    /// then cuts between the corners) or on the carriageway's edge, cycle crossings over the mouth, white or red, none at a sidewalk
    /// crossing; points, arrows and areas whose corners stay are kept.
    /// </summary>
    public sealed class OmsiRoadPieceAutoMarkingsTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const string Street = "walk 2.5 | drive 3.25 back | drive 3.25 | walk 2.5";

        /// <summary>The street with edge lines 0.2 m inside both kerbs, as the road builder draws them in white.</summary>
        private const string LinedStreet = "walk 2.5 right=solid | drive 3.25 back | drive 3.25 right=solid | walk 2.5";

        /// <summary>A1: a cycle path beyond a shoulder; the road builder draws a solid line along the carriageway's edge at the shoulder.</summary>
        private const string CycleStreet = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 1.5 | bike 2 | shoulder 1";

        /// <summary>A1 mirrored: the cycle path beyond a shoulder left of the carriageway.</summary>
        private const string LeftCycleStreet = "shoulder 1 | bike 2 | shoulder 1.5 | drive 3.25 back | drive 3.25 | walk 2.5";

        /// <summary>Holzackerweg: a green verge, then the cycle path and the sidewalk.</summary>
        private const string VergeCycleStreet = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 2 | bike 2 | walk 2";

        /// <summary>Holzackerweg mirrored: the sidewalk, the cycle path and the verge left of the carriageway.</summary>
        private const string LeftVergeCycleStreet = "walk 2 | bike 2 | shoulder 2 | drive 3.25 back | drive 3.25 | walk 2.5";

        private const string VergeStreet = "walk 2 | drive 3.5 back | drive 3.5 | parking 2.5 | walk 2";
        private const string NarrowSide = "drive 2.75 back | drive 2.75";
        private const string SharedSurface = "drive 3 back | drive 3";

        private const string ForeignPath = @"Splines\Test\texture\Foreign.bmp";
        private const string ForeignStreet = "walk 2.5 | drive 3.25 back tex=Foreign.bmp | drive 3.25 tex=Foreign.bmp | walk 2.5";

        private const double Centimetre = 0.01;

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private static OmsiSplineRecord Spline(double length, double radius = 0.0)
        {
            return new OmsiSplineRecord { LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = length, RadiusMeters = radius };
        }

        private static OmsiRoadPieceDefinition Piece(double start, double end, double station, OmsiRoadPieceSide side, double angle)
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, StartStation = start, EndStation = end };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = station, Side = side, AngleDegrees = angle, ProfilePath = SidePath });
            return definition;
        }

        private static OmsiRoadPieceModel Build(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline,
            Func<string, byte[]> readTexture = null)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(main), Sli(side), spline, null, "Test piece", null, readTexture);
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        /// <summary>The piece built again with the suggestion: its markings and its edge line choice.</summary>
        private static OmsiRoadPieceModel BuildWith(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline,
            OmsiPieceMarkingSuggestion suggestion)
        {
            var again = OmsiRoadPieceDefinition.Parse(definition.Write());
            again.SetMarkings(suggestion.Markings);
            again.Mouths[0].CutsEdgeLine = suggestion.CutEdgeLine;
            return Build(main, side, again, spline);
        }

        private static OmsiMarkingAnchor Anchor(IOmsiMarkingFrame frame, string key)
        {
            return frame.ArmAnchors.Single(anchor => anchor.Key == key);
        }

        private static List<OmsiMarkingLine> Lines(OmsiPieceMarkingSuggestion suggestion, OmsiMarkingStyle style)
        {
            return suggestion.Markings.Lines.Where(line => line.Style == style).ToList();
        }

        private static double TOf(OmsiRoadPieceModel model, double x, double y)
        {
            model.Layout.Frame.ToCurve(x, y, out _, out var t);
            return t;
        }

        private static double SOf(OmsiRoadPieceModel model, double x, double y)
        {
            model.Layout.Frame.ToCurve(x, y, out var s, out _);
            return s;
        }

        private static double UpStation(OmsiRoadPieceModel model) => model.Layout.Corners.Single(corner => corner.Upstream).MainStation;
        private static double DownStation(OmsiRoadPieceModel model) => model.Layout.Corners.Single(corner => !corner.Upstream).MainStation;

        /// <summary>
        /// Asserts the give-way row's line lies across the lanes coming in (the side profile's left lane), beyond <paramref name="clear"/>,
        /// and the row as near the main road as it can: one of its anchors on that line (at an oblique angle not one of the give-way line's),
        /// or on a bend up to <paramref name="bendSlack"/> beyond it, where the row keeps its straight chord off the line.
        /// </summary>
        private static OmsiMarkingLine AssertGiveWay(OmsiRoadPieceModel model, IOmsiMarkingFrame frame, OmsiPieceMarkingSuggestion suggestion, double sigma,
            double clear, double bendSlack = 0.0)
        {
            var line = Lines(suggestion, OmsiMarkingStyle.GiveWayLine).Single();
            var from = Anchor(frame, line.From);
            var to = Anchor(frame, line.To);
            Assert.AreEqual(new[] { 2, 2 }, new[] { from.Arm, to.Arm });
            Assert.AreEqual(new[] { 1, 1 }, new[] { from.Row, to.Row });
            // The lane coming in lies left of the side arm's axis, as seen leaving the piece.
            Assert.AreEqual(-2.75, from.Lateral, Centimetre);
            Assert.AreEqual(0.0, to.Lateral, Centimetre);
            Assert.AreEqual(0.0, line.Curvature);
            Assert.GreaterOrEqual(sigma * TOf(model, from.X, from.Y), clear - Centimetre);
            Assert.GreaterOrEqual(sigma * TOf(model, to.X, to.Y), clear - Centimetre);
            var nearest = frame.ArmAnchors.Where(anchor => anchor.Arm == 2 && anchor.Row == 1).Min(anchor => sigma * TOf(model, anchor.X, anchor.Y));
            Assert.GreaterOrEqual(nearest, clear - Centimetre, "the give-way row keeps clear");
            Assert.LessOrEqual(nearest, clear + Math.Max(Centimetre, bendSlack), "the give-way row lies as near the main road as it can");
            return line;
        }

        /// <summary>Asserts the broken edge line runs from arm 0's to arm 1's row 1 at t, along the bend.</summary>
        private static void AssertBrokenEdgeLine(OmsiRoadPieceModel model, IOmsiMarkingFrame frame, OmsiPieceMarkingSuggestion suggestion, double t)
        {
            var line = Lines(suggestion, OmsiMarkingStyle.BrokenEdgeLine).Single();
            var from = Anchor(frame, line.From);
            var to = Anchor(frame, line.To);
            Assert.AreEqual(0, from.Arm);
            Assert.AreEqual(1, to.Arm);
            Assert.AreEqual(1, from.Row);
            Assert.AreEqual(1, to.Row);
            Assert.AreEqual(UpStation(model), SOf(model, from.X, from.Y), Centimetre);
            Assert.AreEqual(DownStation(model), SOf(model, to.X, to.Y), Centimetre);
            foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                Assert.AreEqual(t, TOf(model, point[0], point[1]), Centimetre, "the broken edge line follows the main road");
        }

        // ---- The mouth's lines ----

        [TestCase(0.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Left, 90.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Right, 45.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Left, 135.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Right, 135.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Left, 135.0)]
        public void AMouthGetsAGiveWayLineAndABrokenEdgeLineOnTheProfilesEdgeLineWhichIsCut(double radius, OmsiRoadPieceSide side, double angle)
        {
            var definition = Piece(0, 80, 40, side, angle);
            var model = Build(LinedStreet, NarrowSide, definition, Spline(100, radius));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            Assert.IsTrue(suggestion.CutEdgeLine, "the road builder's edge line is cut at the mouth");
            CollectionAssert.IsEmpty(suggestion.Warnings);
            Assert.AreEqual(0, suggestion.ReplacedLines);
            Assert.AreEqual(2, suggestion.Markings.Lines.Count, "a give-way line and a broken edge line, no cycle crossing, no arrows");
            CollectionAssert.IsEmpty(suggestion.Markings.Arrows);
            // Right behind the broken edge line (0.25 m wide) on the profile's edge line at 3.05 m: half a give-way line (0.5 m) beyond it.
            AssertGiveWay(model, frame, suggestion, sigma, 3.05 + 0.125 + 0.25, radius == 0.0 ? 0.0 : 0.06);
            AssertBrokenEdgeLine(model, frame, suggestion, sigma * 3.05);
        }

        [Test]
        public void WithoutAnEdgeLineOfItsOwnTheBrokenEdgeLineLiesOnTheCarriagewaysEdgeAndNothingIsCut()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
            {
                var model = Build(Street, NarrowSide, Piece(10, 90, 40, side, 70), Spline(100, 150));
                var frame = OmsiRoadPieceMarkingFrame.Of(model);
                var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
                Assert.IsFalse(suggestion.CutEdgeLine);
                CollectionAssert.IsEmpty(suggestion.Warnings, "no texture was read, so none is known to carry a line");
                AssertBrokenEdgeLine(model, frame, suggestion, sigma * 3.25);
                CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.EdgeLineStrips(model.MainShown, model.MainLayers, side));
            }
        }

        [Test]
        public void SharkTeethAloneLieOnTheGiveWayRowAndBesideAGiveWayLineBehindIt()
        {
            var model = Build(Street, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var teethOnly = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Teeth });
            var both = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Both });
            Assert.IsEmpty(Lines(teethOnly, OmsiMarkingStyle.GiveWayLine));
            Assert.AreEqual(1, Lines(both, OmsiMarkingStyle.GiveWayLine).Count);
            var row = frame.ArmAnchors.First(anchor => anchor.Arm == 2 && anchor.Row == 1);
            frame.LocateOn(2, row.X, row.Y, out var stop, out _);

            List<double[][]> Teeth(OmsiPieceMarkingSuggestion suggestion)
            {
                var lines = suggestion.Markings.Lines;
                var anchors = OmsiJunctionMarkings.AllAnchors(frame, suggestion.Markings);
                var teeth = new List<double[][]>();
                foreach (var piece in OmsiJunctionMarkings.Pieces(frame, anchors, lines))
                    teeth.AddRange(OmsiJunctionMarkings.ToothTriangles(frame, anchors, lines, piece));
                return teeth;
            }

            var info = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.SharkTeeth);
            var behind = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.GiveWayLine).Width / 2.0 + OmsiJunctionMarkings.TeethClearance;
            foreach (var (teeth, start) in new[] { (Teeth(teethOnly), stop), (Teeth(both), stop + behind) })
            {
                Assert.AreEqual(4, teeth.Count, "2.75 m of lane holds four teeth");
                foreach (var tooth in teeth)
                {
                    // Bases on their line, tips out along the side arm, towards the traffic giving way.
                    frame.LocateOn(2, tooth[0][0], tooth[0][1], out var baseA, out _);
                    frame.LocateOn(2, tooth[1][0], tooth[1][1], out var baseB, out _);
                    frame.LocateOn(2, tooth[2][0], tooth[2][1], out var tip, out _);
                    Assert.AreEqual(start, baseA, 1e-6);
                    Assert.AreEqual(start, baseB, 1e-6);
                    Assert.AreEqual(start + info.Width, tip, 1e-6);
                }
            }
            // Built in, both lie in the white markings.
            var built = BuildWith(Street, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Spline(100), both);
            Assert.IsTrue(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.WhiteTexture && mesh.Triangles.Count > 0));
        }

        // ---- Cycle crossings ----

        [TestCase(0.0, OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 120.0)]
        public void A1ACyclePathOverTheMouthGetsACycleCrossingWithTheGiveWayLineBehindIt(double radius, OmsiRoadPieceSide side, double angle)
        {
            var definition = Piece(10, 90, 40, side, angle);
            var model = Build(CycleStreet, NarrowSide, definition, Spline(100, radius));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            var cycle = model.MainLayers.ByIndex(band.LayerIndex);

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            // On the band's inner and outer edge, from arm 0's corner to arm 1's, along the bend.
            foreach (var (line, t) in new[] { (crossing[0], cycle.Left), (crossing[1], cycle.Right) })
            {
                Assert.AreEqual(0, Anchor(frame, line.From).Arm);
                Assert.AreEqual(1, Anchor(frame, line.To).Arm);
                Assert.AreEqual(2, Anchor(frame, line.From).Row);
                Assert.AreEqual(2, Anchor(frame, line.To).Row);
                // The frame takes the corners from the band's ring, which lies on its edge to 2 cm in a bend.
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                    Assert.AreEqual(t, TOf(model, point[0], point[1]), 0.02);
            }
            // The give-way line lies behind the crossing; the broken edge line on the carriageway's edge line at the shoulder, cut.
            AssertGiveWay(model, frame, suggestion, 1.0, cycle.Right + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
            Assert.IsTrue(suggestion.CutEdgeLine);
            AssertBrokenEdgeLine(model, frame, suggestion, 2.25);
            // White by default (F5): no area.
            CollectionAssert.IsEmpty(suggestion.Markings.Areas);
            var built = BuildWith(CycleStreet, NarrowSide, definition, Spline(100, radius), suggestion);
            Assert.IsFalse(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture));
        }

        [TestCase(0.0, 120.0)]
        [TestCase(150.0, 90.0)]
        [TestCase(-150.0, 60.0)]
        public void A1OnTheLeftACycleCrossingRedOrWhiteLiesOnTheBandWithTheGiveWayLineBehindIt(double radius, double angle)
        {
            var definition = Piece(10, 90, 40, OmsiRoadPieceSide.Left, angle);
            var model = Build(LeftCycleStreet, NarrowSide, definition, Spline(100, radius));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            var cycle = model.MainLayers.ByIndex(band.LayerIndex);
            Assert.Less(cycle.Right, 0.0, "the cycle path lies left of the main road's axis");

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { RedCycleCrossing = true });
            CollectionAssert.IsEmpty(suggestion.Warnings);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            // The edge nearer the main road first: on the left that is the band's right edge.
            foreach (var (line, t) in new[] { (crossing[0], cycle.Right), (crossing[1], cycle.Left) })
            {
                Assert.AreEqual(new[] { 0, 1 }, new[] { Anchor(frame, line.From).Arm, Anchor(frame, line.To).Arm });
                Assert.AreEqual(new[] { 2, 2 }, new[] { Anchor(frame, line.From).Row, Anchor(frame, line.To).Row });
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                    Assert.AreEqual(t, TOf(model, point[0], point[1]), 0.02);
            }
            AssertGiveWay(model, frame, suggestion, -1.0, -cycle.Left + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
            Assert.IsTrue(suggestion.CutEdgeLine);
            AssertBrokenEdgeLine(model, frame, suggestion, -2.25);

            // The red area: arm 0's inner and outer corner, then arm 1's outer and inner one, as on the right.
            var area = suggestion.Markings.Areas.Single();
            Assert.AreEqual(OmsiMarkingFill.Red, area.Fill);
            CollectionAssert.AreEqual(new[] { crossing[0].From, crossing[1].From, crossing[1].To, crossing[0].To }, area.Corners);
            var built = BuildWith(LeftCycleStreet, NarrowSide, definition, Spline(100, radius), suggestion);
            Assert.IsTrue(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture && mesh.Triangles.Count > 0));
            var white = OmsiRoadPieceMarkings.Suggest(model, suggestion.Markings);
            CollectionAssert.IsEmpty(white.Markings.Areas);
            Assert.AreEqual(1, white.RemovedAreas);
        }

        [Test]
        public void AMouthOnTheOtherSideOfACycleStreetGetsNoCycleCrossing()
        {
            var model = Build(CycleStreet, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Left, 90), Spline(100));
            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            Assert.IsEmpty(Lines(suggestion, OmsiMarkingStyle.CycleCrossing));
            AssertBrokenEdgeLine(model, OmsiRoadPieceMarkingFrame.Of(model), suggestion, -4.25);
        }

        [Test]
        public void HolzackerwegACycleCrossingSetBackBehindAVergeLiesOnTheBandAsLaidOut()
        {
            var definition = Piece(0, 100, 50, OmsiRoadPieceSide.Right, 90);
            var layers = OmsiCrossSectionLayers.Classify(Sli(VergeCycleStreet), MainPath, false);
            var bike = layers.RightSide.First(layer => layer.Kind == OmsiLayerKind.CyclePath);
            definition.Mouths[0].UpstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            definition.Mouths[0].DownstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            var model = Build(VergeCycleStreet, NarrowSide, definition, Spline(120));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            var shift = band.Shift(model.Layout.Frame.MouthStation);
            Assert.AreEqual(3.0, shift, Centimetre, "the band is set back over the mouth");

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            // Each line runs along the band's edge as laid out, set back: every point lies on the ring of the band's shape.
            foreach (var line in crossing)
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                {
                    var nearest = double.MaxValue;
                    for (var index = 0; index < band.Points.Count; index++)
                    {
                        var a = band.Points[index];
                        var b = band.Points[(index + 1) % band.Points.Count];
                        nearest = Math.Min(nearest, Distance(point[0], point[1], a.X, a.Y, b.X, b.Y));
                    }
                    Assert.Less(nearest, 0.02, line.From + "-" + line.To + " leaves the band's edge");
                }
            var outer = band.Points.Max(point => point.T);
            AssertGiveWay(model, frame, suggestion, 1.0, outer + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
        }

        [Test]
        public void HolzackerwegOnTheLeftACycleCrossingSetBackBehindAVergeLiesOnTheBandAsLaidOut()
        {
            var definition = Piece(0, 100, 50, OmsiRoadPieceSide.Left, 90);
            var layers = OmsiCrossSectionLayers.Classify(Sli(LeftVergeCycleStreet), MainPath, false);
            var bike = layers.LeftSide.First(layer => layer.Kind == OmsiLayerKind.CyclePath);
            definition.Mouths[0].UpstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            definition.Mouths[0].DownstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            var model = Build(LeftVergeCycleStreet, NarrowSide, definition, Spline(120));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            Assert.AreEqual(3.0, Math.Abs(band.Shift(model.Layout.Frame.MouthStation)), Centimetre, "the band is set back over the mouth");

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            CollectionAssert.IsEmpty(suggestion.Warnings);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            foreach (var line in crossing)
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                {
                    var nearest = double.MaxValue;
                    for (var index = 0; index < band.Points.Count; index++)
                    {
                        var a = band.Points[index];
                        var b = band.Points[(index + 1) % band.Points.Count];
                        nearest = Math.Min(nearest, Distance(point[0], point[1], a.X, a.Y, b.X, b.Y));
                    }
                    Assert.Less(nearest, 0.02, line.From + "-" + line.To + " leaves the band's edge");
                }
            // The inner line nearer the main road than the outer one.
            Assert.Greater(TOf(model, Anchor(frame, crossing[0].From).X, Anchor(frame, crossing[0].From).Y),
                TOf(model, Anchor(frame, crossing[1].From).X, Anchor(frame, crossing[1].From).Y));
            var outer = -band.Points.Min(point => point.T);
            AssertGiveWay(model, frame, suggestion, -1.0, outer + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
        }

        private static OmsiMarkingAnchor RowAnchor(int arm, int row, int index, double lateral)
        {
            return new OmsiMarkingAnchor { Arm = arm, Row = row, Index = index, Lateral = lateral, Kind = "edge" };
        }

        [Test]
        public void CycleCrossingsPairOnlyWhenBothArmsHaveTheSameEvenNumberOfCorners()
        {
            // On the right (sigma 1), away from the main road is -lateral on arm 0 and lateral on arm 1.
            var matched = new List<OmsiMarkingAnchor> { RowAnchor(0, 2, 0, -6.0), RowAnchor(0, 2, 1, -4.0), RowAnchor(1, 2, 1, 6.0), RowAnchor(1, 2, 0, 4.0) };
            var warnings = new List<string>();
            var bands = OmsiRoadPieceMarkings.CycleCrossings(matched, 1.0, warnings);
            CollectionAssert.IsEmpty(warnings);
            Assert.AreEqual(new[] { "0.2.1", "0.2.0", "1.2.0", "1.2.1" }, bands.Single().Select(anchor => anchor.Key).ToArray());

            CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.CycleCrossings(new List<OmsiMarkingAnchor>(), 1.0, warnings));
            CollectionAssert.IsEmpty(warnings, "no cycle path, nothing to report");

            // Three corners on arm 1 against two on arm 0, and three on each: no pairing by index.
            var uneven = new List<OmsiMarkingAnchor>(matched) { RowAnchor(1, 2, 2, 8.0) };
            var odd = new List<OmsiMarkingAnchor>(uneven) { RowAnchor(0, 2, 2, -8.0) };
            Assert.AreEqual(new[] { 3, 3 }, new[] { odd.Count(anchor => anchor.Arm == 0), odd.Count(anchor => anchor.Arm == 1) });
            foreach (var anchors in new[] { uneven, odd })
            {
                warnings.Clear();
                CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.CycleCrossings(anchors, 1.0, warnings));
                CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.UnmatchedCycleCrossingWarning }, warnings);
            }
        }

        private static double Distance(double x, double y, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            var length = dx * dx + dy * dy;
            var share = length < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - ax) * dx + (y - ay) * dy) / length));
            return Math.Sqrt(Math.Pow(x - ax - dx * share, 2) + Math.Pow(y - ay - dy * share, 2));
        }

        [Test]
        public void BeuthenerStrasseARedCycleCrossingIsASwitchAndAutoDoesNotPileItUp()
        {
            var definition = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(CycleStreet, NarrowSide, definition, Spline(100));
            var red = new OmsiPieceMarkingOptions { RedCycleCrossing = true };

            var first = OmsiRoadPieceMarkings.Suggest(model, null, red);
            var area = first.Markings.Areas.Single();
            Assert.AreEqual(OmsiMarkingFill.Red, area.Fill);
            var crossing = Lines(first, OmsiMarkingStyle.CycleCrossing);
            // Its corners: arm 0's inner and outer corner, then arm 1's outer and inner one, so its sides follow the two lines.
            CollectionAssert.AreEqual(new[] { crossing[0].From, crossing[1].From, crossing[1].To, crossing[0].To }, area.Corners);
            var built = BuildWith(CycleStreet, NarrowSide, definition, Spline(100), first);
            Assert.IsTrue(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture && mesh.Triangles.Count > 0));
            Assert.IsTrue(built.Generated.Files.ContainsKey("texture\\" + OmsiJunctionMarkings.RedTexture));

            // Again with red: still one area. Without red: the red crossing goes.
            var again = OmsiRoadPieceMarkings.Suggest(model, first.Markings, red);
            Assert.AreEqual(1, again.Markings.Areas.Count);
            Assert.AreEqual(0, again.RemovedAreas);
            Assert.AreEqual(first.Markings.Lines.Count, again.ReplacedLines);
            var white = OmsiRoadPieceMarkings.Suggest(model, first.Markings, new OmsiPieceMarkingOptions());
            CollectionAssert.IsEmpty(white.Markings.Areas);
            Assert.AreEqual(1, white.RemovedAreas);
        }

        /// <summary>A piece whose sidewalk on the mouth's side runs across the mouth: a sidewalk crossing (Gehwegüberfahrt).</summary>
        private static OmsiRoadPieceDefinition SidewalkCrossing(string main, OmsiRoadPieceSide side, double angle)
        {
            var definition = Piece(20, 80, 40, side, angle);
            var layers = OmsiCrossSectionLayers.Classify(Sli(main), MainPath, false);
            var sidewalk = (side == OmsiRoadPieceSide.Right ? layers.RightSide : layers.LeftSide).First(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            return definition;
        }

        [Test]
        public void A3ASidewalkCrossingGetsNoGiveWayLineNoBrokenEdgeLineAndNoCycleCrossing()
        {
            var definition = SidewalkCrossing(VergeStreet, OmsiRoadPieceSide.Right, 90);
            var model = Build(VergeStreet, SharedSurface, definition, Spline(120));
            Assert.IsNotNull(model.Layout.Crossing, "a sidewalk crossing (Gehwegüberfahrt)");

            // Lines Auto set before (as an earlier version did there) are replaced; a point and an area on existing corners stay.
            var current = new OmsiMarkingSet();
            current.Lines.Add(new OmsiMarkingLine { From = "2.1.0", To = "2.1.1", Style = OmsiMarkingStyle.GiveWayLine });
            current.Lines.Add(new OmsiMarkingLine { From = "0.1.0", To = "1.1.0", Style = OmsiMarkingStyle.BrokenEdgeLine });
            current.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 12, Across = -1.5 });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { "1.0.1", "1.0.2", "p0" });
            current.Areas.Add(area);

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, current, new OmsiPieceMarkingOptions { RedCycleCrossing = true, GiveWay = OmsiGiveWayMarking.Both });
            Assert.AreEqual(2, suggestion.ReplacedLines);
            CollectionAssert.IsEmpty(suggestion.Markings.Lines, "neither a give-way line, shark teeth, a broken edge line nor a cycle crossing");
            CollectionAssert.IsEmpty(suggestion.Warnings);
            Assert.IsFalse(suggestion.CutEdgeLine);
            Assert.AreEqual("p0", suggestion.Markings.Points.Single().Key);
            CollectionAssert.AreEqual(area.Corners, suggestion.Markings.Areas.Single().Corners);
            BuildWith(VergeStreet, SharedSurface, definition, Spline(120), suggestion);
        }

        [TestCase(OmsiRoadPieceSide.Right, 90.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Left, 70.0, 150.0)]
        public void AtASidewalkCrossingTheProfilesEdgeLineRunsOnUnlessTheUserCutsIt(OmsiRoadPieceSide side, double angle, double radius)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var definition = SidewalkCrossing(LinedStreet, side, angle);
            var model = Build(LinedStreet, SharedSurface, definition, Spline(120, radius));
            Assert.IsNotNull(model.Layout.Crossing, "a sidewalk crossing (Gehwegüberfahrt)");
            Assert.IsTrue(OmsiRoadPieceMarkings.HasProfileEdgeLine(model));

            // The panel starts with the edge line kept there, though the profile has one to cut.
            var options = OmsiRoadPieceMarkings.DefaultOptions(model, null);
            Assert.AreEqual(false, options.CutEdgeLine);
            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, options);
            Assert.IsFalse(suggestion.CutEdgeLine);
            CollectionAssert.IsEmpty(suggestion.Markings.Lines);
            var built = BuildWith(LinedStreet, SharedSurface, definition, Spline(120, radius), suggestion);
            StringAssert.Contains(" edgeline=keep", built.Generated.Sco);
            var middle = (UpStation(built) + DownStation(built)) / 2.0;
            Assert.IsTrue(ProfileLineTriangles(built).Any(triangle => triangle[0] < middle && triangle[1] > middle && Math.Abs(triangle[2] - sigma * 3.05) < 0.2),
                "the edge line runs across the sidewalk crossing");
            Assert.IsTrue(OmsiRoadPieceMarkings.Suggest(model, null).CutEdgeLine == false, "without a choice it is kept too");

            // The user's cut stays possible: the line is cut, Auto lays no broken edge line over the gap.
            var cut = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = true });
            Assert.IsTrue(cut.CutEdgeLine);
            CollectionAssert.IsEmpty(cut.Markings.Lines);
            var cutModel = BuildWith(LinedStreet, SharedSurface, definition, Spline(120, radius), cut);
            Assert.IsFalse(ProfileLineTriangles(cutModel).Any(triangle => triangle[0] < middle && triangle[1] > middle && Math.Abs(triangle[2] - sigma * 3.05) < 0.2));
            Assert.AreEqual(true, OmsiRoadPieceMarkings.DefaultOptions(cutModel, null).CutEdgeLine, "a stored cut stays the panel's choice");
        }

        // ---- The cut edge line ----

        /// <summary>
        /// The triangles of the profile's own line strips (in the road builder's line textures, not the piece's own markings), each as the
        /// least and greatest s and the middle t of its corners.
        /// </summary>
        private static List<double[]> ProfileLineTriangles(OmsiRoadPieceModel model)
        {
            var triangles = new List<double[]>();
            foreach (var mesh in model.Meshes)
            {
                if (!mesh.Texture.StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase) || model.Generated.Files.ContainsKey("texture\\" + mesh.Texture))
                    continue;
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    double low = double.MaxValue, high = double.MinValue, t = 0.0;
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var vertex = mesh.Triangles[index + corner];
                        model.Layout.Frame.ToCurve(mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 2], out var s, out var each);
                        low = Math.Min(low, s);
                        high = Math.Max(high, s);
                        t += each / 3.0;
                    }
                    triangles.Add(new[] { low, high, t });
                }
            }
            return triangles;
        }

        [TestCase(0.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 135.0)]
        public void TheCutEdgeLineStopsAtTheCornersAndTheBrokenEdgeLineLiesWhereItWas(double radius, OmsiRoadPieceSide side, double angle)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var definition = Piece(0, 80, 40, side, angle);
            var kept = Build(LinedStreet, NarrowSide, definition, Spline(100, radius));
            var up = UpStation(kept);
            var down = DownStation(kept);
            var middle = (up + down) / 2.0;
            bool Covers(double[] triangle, double s) => triangle[0] < s && triangle[1] > s;
            bool OnMouthSide(double[] triangle) => Math.Abs(triangle[2] - sigma * 3.05) < 0.2;
            Assert.IsTrue(ProfileLineTriangles(kept).Any(triangle => Covers(triangle, middle) && OnMouthSide(triangle)), "kept, the edge line runs across the mouth");

            var suggestion = OmsiRoadPieceMarkings.Suggest(kept, null);
            // Only the broken edge line, so the piece's own white mesh is that line alone.
            suggestion.Markings.Lines.RemoveAll(line => line.Style != OmsiMarkingStyle.BrokenEdgeLine);
            var cut = BuildWith(LinedStreet, NarrowSide, definition, Spline(100, radius), suggestion);
            StringAssert.Contains(" edgeline=cut\r\n", cut.Generated.Sco);
            var lines = ProfileLineTriangles(cut).FindAll(OnMouthSide);
            Assert.IsFalse(lines.Any(triangle => triangle[1] > up + 0.01 && triangle[0] < down - 0.01), "cut, the edge line stops at the corners");
            Assert.AreEqual(up, lines.Where(triangle => triangle[0] < middle).Max(triangle => triangle[1]), Centimetre, "it reaches the upstream corner");
            Assert.AreEqual(down, lines.Where(triangle => triangle[1] > middle).Min(triangle => triangle[0]), Centimetre, "it starts again at the downstream corner");
            // The far side's line runs on.
            Assert.IsTrue(ProfileLineTriangles(cut).Any(triangle => Covers(triangle, middle) && Math.Abs(triangle[2] + sigma * 3.05) < 0.2));

            // The broken edge line of the piece's own markings lies where the cut line was, between the corners.
            var own = cut.Meshes.Single(mesh => mesh.Texture.StartsWith("MapWorks_marking_white", StringComparison.OrdinalIgnoreCase) &&
                                               cut.Generated.Files.ContainsKey("texture\\" + mesh.Texture));
            var half = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.BrokenEdgeLine).Width / 2.0;
            var onIt = 0;
            for (var index = 0; index < own.Positions.Count; index += 3)
            {
                cut.Layout.Frame.ToCurve(own.Positions[index], own.Positions[index + 2], out var s, out var t);
                onIt++;
                Assert.AreEqual(half, Math.Abs(t - sigma * 3.05), Centimetre);
                Assert.GreaterOrEqual(s, up - Centimetre);
                Assert.LessOrEqual(s, down + Centimetre);
            }
            Assert.Greater(onIt, 8);
        }

        /// <summary>
        /// The profile's own edge line on the mouth's side between the corners, sampled every half metre at t = <paramref name="edgeT"/>:
        /// (s, the line's height above the piece's other surfaces there); the height is NaN where no line lies.
        /// </summary>
        private static List<double[]> EdgeLineOverTheMouth(OmsiRoadPieceModel model, double edgeT)
        {
            var surface = new OmsiBuiltSurface(model.Meshes);
            var lineMeshes = new List<OmsiGeneratedMesh>();
            foreach (var mesh in model.Meshes)
            {
                if (!mesh.Texture.StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase) || model.Generated.Files.ContainsKey("texture\\" + mesh.Texture))
                    continue;
                // Under another name, so the surface index takes the line itself.
                var copy = new OmsiGeneratedMesh { Texture = "line.bmp" };
                copy.Positions.AddRange(mesh.Positions);
                copy.Triangles.AddRange(mesh.Triangles);
                lineMeshes.Add(copy);
            }
            var line = new OmsiBuiltSurface(lineMeshes);
            double up = UpStation(model), down = DownStation(model);
            var found = new List<double[]>();
            for (var s = up + 0.05; s <= down - 0.05; s += 0.5)
            {
                model.Layout.Frame.ToLocal(s, edgeT, out var x, out var y);
                var height = line.NearestBelow(x, y, 1e6, 1e6);
                var below = height.HasValue ? surface.NearestBelow(x, y, height.Value, height.Value - 0.001) : null;
                found.Add(new[] { s, height.HasValue && below.HasValue ? height.Value - below.Value : double.NaN });
            }
            return found;
        }

        [TestCase(OmsiRoadPieceSide.Right, 90.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Right, 60.0, 150.0)]
        [TestCase(OmsiRoadPieceSide.Left, 90.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Left, 120.0, -150.0)]
        public void BesideACyclePathTheEdgeLineRunsAcrossTheMouthUnlessItIsCut(OmsiRoadPieceSide side, double angle, double radius)
        {
            // A1: the road builder's edge line lies on the carriageway's edge, where the shoulder before the cycle path starts; it belongs
            // to the shoulder, which ends at the corners. It runs on across the mouth all the same, unless the piece cuts it.
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var main = side == OmsiRoadPieceSide.Right ? CycleStreet : LeftCycleStreet;
            var definition = Piece(10, 90, 40, side, angle);
            var never = Build(main, NarrowSide, definition, Spline(100, radius));
            var edgeT = sigma * OmsiRoadPieceMarkings.MouthEdge(never.MainShown, never.MainLayers, sigma);
            Assert.IsTrue(OmsiRoadPieceMarkings.HasProfileEdgeLine(never));
            Assert.IsNull(never.Mouth.CutsEdgeLine);

            var kept = OmsiRoadPieceMarkings.Suggest(never, null, new OmsiPieceMarkingOptions { CutEdgeLine = false });
            Assert.IsFalse(kept.CutEdgeLine);
            var keptModel = BuildWith(main, NarrowSide, definition, Spline(100, radius), kept);
            foreach (var model in new[] { never, keptModel })
            {
                // Every half metre between the corners the line lies on the mouth's surface (4 cm beyond the asphalt's edge, its outer half), the profile's 2 cm above it.
                var over = EdgeLineOverTheMouth(model, edgeT + sigma * 0.04);
                Assert.Greater(over.Count, 20);
                foreach (var sample in over)
                    Assert.AreEqual(0.02, sample[1], 0.005, "the line's height above the surface at s " + sample[0].ToString("0.00"));
            }

            // Cut: it stops at the corners, and the broken edge line lies on it.
            var cut = OmsiRoadPieceMarkings.Suggest(never, null, new OmsiPieceMarkingOptions { CutEdgeLine = true });
            Assert.IsTrue(cut.CutEdgeLine);
            AssertBrokenEdgeLine(never, OmsiRoadPieceMarkingFrame.Of(never), cut, edgeT);
            var cutModel = BuildWith(main, NarrowSide, definition, Spline(100, radius), cut);
            StringAssert.Contains(" edgeline=cut", cutModel.Generated.Sco);
            double cutUp = UpStation(cutModel), cutDown = DownStation(cutModel);
            var lines = ProfileLineTriangles(cutModel).FindAll(triangle => Math.Abs(triangle[2] - edgeT) < 0.2);
            // (The shoulder's round corner carries a metre of the line along its curve, as before.)
            Assert.IsFalse(lines.Any(triangle => triangle[1] > cutUp + 1.5 && triangle[0] < cutDown - 1.5), "cut, the edge line stops at the corners");
            Assert.IsTrue(EdgeLineOverTheMouth(cutModel, edgeT + sigma * 0.04).Where(sample => sample[0] > cutUp + 1.5 && sample[0] < cutDown - 1.5).All(sample => double.IsNaN(sample[1])));
            Assert.AreEqual(cutUp, lines.Where(triangle => triangle[1] <= cutUp + Centimetre).Max(triangle => triangle[1]), Centimetre, "it reaches the upstream corner");
            Assert.AreEqual(cutDown, lines.Where(triangle => triangle[0] >= cutDown - Centimetre).Min(triangle => triangle[0]), Centimetre,
                "it starts again at the downstream corner");
        }

        // ---- A cut edge line at a sidewalk crossing (review of 5dc205a) ----

        [TestCase(OmsiRoadPieceSide.Right, 90.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Left, 70.0, 150.0)]
        public void ACutEdgeLineAtASidewalkCrossingIsReportedStoredOrChosen(OmsiRoadPieceSide side, double angle, double radius)
        {
            var definition = SidewalkCrossing(LinedStreet, side, angle);
            var model = Build(LinedStreet, SharedSurface, definition, Spline(120, radius));
            Assert.IsNotNull(model.Layout.Crossing);

            // Kept, as the panel starts there: nothing to report.
            CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.Suggest(model, null, OmsiRoadPieceMarkings.DefaultOptions(model, null)).Warnings);
            // Chosen by the user: cut, no broken line, and a warning.
            var chosen = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = true });
            Assert.IsTrue(chosen.CutEdgeLine);
            CollectionAssert.IsEmpty(Lines(chosen, OmsiMarkingStyle.BrokenEdgeLine));
            CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.CutAtSidewalkCrossingWarning }, chosen.Warnings);

            // Stored with the piece (edgeline=cut): the panel starts with it and Auto reports it the same.
            var stored = OmsiRoadPieceDefinition.Parse(definition.Write());
            stored.Mouths[0].CutsEdgeLine = true;
            var cutModel = Build(LinedStreet, SharedSurface, stored, Spline(120, radius));
            var options = OmsiRoadPieceMarkings.DefaultOptions(cutModel, null);
            Assert.AreEqual(true, options.CutEdgeLine);
            var again = OmsiRoadPieceMarkings.Suggest(cutModel, null, options);
            Assert.IsTrue(again.CutEdgeLine);
            CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.CutAtSidewalkCrossingWarning }, again.Warnings);

            // Without an edge line of its own there is nothing cut to report.
            var plain = Build(VergeStreet, SharedSurface, SidewalkCrossing(VergeStreet, side, angle), Spline(120, radius));
            Assert.IsFalse(OmsiRoadPieceMarkings.HasProfileEdgeLine(plain));
            CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.Suggest(plain, null, new OmsiPieceMarkingOptions { CutEdgeLine = true }).Warnings);
        }

        // ---- An edge line over the asphalt's edge at a sidewalk crossing (review of 5dc205a) ----

        /// <summary>
        /// A1-like: the road builder's edge line 2.19 to 2.31 m, on the asphalt's edge at 2.25 m before a verge at carriageway height,
        /// reaching 6 cm over it; and with a verge only 0.5 m wide, so the crossing's lowered kerb and ramp lie near the line.
        /// </summary>
        private const string LinedVergeRight = "walk 2 | drive 3.5 back | drive 3.5 | shoulder 2.5 | walk 2";
        private const string LinedVergeLeft = "walk 2 | shoulder 2.5 | drive 3.5 back | drive 3.5 | walk 2";
        private const string LinedNarrowVergeRight = "walk 2 | drive 3.5 back | drive 3.5 | shoulder 0.5 | walk 2";
        private const string LinedNarrowVergeLeft = "walk 2 | shoulder 0.5 | drive 3.5 back | drive 3.5 | walk 2";

        [TestCase(LinedVergeRight, OmsiRoadPieceSide.Right, 90.0, 0.0)]
        [TestCase(LinedVergeLeft, OmsiRoadPieceSide.Left, 70.0, 150.0)]
        [TestCase(LinedNarrowVergeRight, OmsiRoadPieceSide.Right, 110.0, -150.0)]
        [TestCase(LinedNarrowVergeLeft, OmsiRoadPieceSide.Left, 90.0, 0.0)]
        public void AtASidewalkCrossingAnEdgeLineOverTheAsphaltsEdgeLiesAboveEverySurfaceUnderIt(string main, OmsiRoadPieceSide side, double angle,
            double radius)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var definition = SidewalkCrossing(main, side, angle);
            var model = Build(main, SharedSurface, definition, Spline(120, radius));
            Assert.IsNotNull(model.Layout.Crossing, "a sidewalk crossing (Gehwegüberfahrt)");
            var strips = OmsiRoadPieceMarkings.EdgeLineStrips(model.MainShown, model.MainLayers, side);
            Assert.AreEqual(1, strips.Count, "the road builder's edge line on the asphalt's edge");
            var points = model.MainShown.Strips[strips[0]].Points;
            double low = points.Min(point => sigma * point.X), high = points.Max(point => sigma * point.X);
            var edge = OmsiRoadPieceMarkings.MouthEdge(model.MainShown, model.MainLayers, sigma);
            Assert.Less(low, edge);
            Assert.Greater(high, edge, "the line reaches over the asphalt's edge");

            // Kept (as Auto keeps it there), the line runs on along the whole piece, over the mouth and past the crossing's lowered kerb
            // and ramps; every point of it lies at least 1 cm above the highest surface under it. The line is the strip as the profile
            // draws it, its triangles' corners on its edges (the piece of line the shoulder's corner carries round the kerb arc is
            // another matter, review finding 2, left to the hand test).
            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, OmsiRoadPieceMarkings.DefaultOptions(model, null));
            Assert.IsFalse(suggestion.CutEdgeLine);
            var built = BuildWith(main, SharedSurface, definition, Spline(120, radius), suggestion);
            var frame = built.Layout.Frame;
            var strip = new OmsiGeneratedMesh { Texture = "line.bmp" };
            foreach (var mesh in built.Meshes)
            {
                if (!mesh.Texture.StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase) || built.Generated.Files.ContainsKey("texture\\" + mesh.Texture))
                    continue;
                for (var index = 0; index + 2 < mesh.Triangles.Count; index += 3)
                {
                    var corners = new[] { mesh.Triangles[index], mesh.Triangles[index + 1], mesh.Triangles[index + 2] };
                    if (!corners.All(corner =>
                        {
                            frame.ToCurve(mesh.Positions[corner * 3], mesh.Positions[corner * 3 + 2], out _, out var t);
                            return Math.Abs(sigma * t - low) < 0.001 || Math.Abs(sigma * t - high) < 0.001;
                        }))
                        continue;
                    foreach (var corner in corners)
                    {
                        strip.Triangles.Add(strip.Positions.Count / 3);
                        strip.Positions.AddRange(new[] { mesh.Positions[corner * 3], mesh.Positions[corner * 3 + 1], mesh.Positions[corner * 3 + 2] });
                    }
                }
            }
            var line = new OmsiBuiltSurface(new[] { strip });
            var surface = new OmsiBuiltSurface(built.Meshes);

            // The highest of a surface under a point at (s, t), or where there is none, the highest the nearest across the road: on a
            // bend the strips' straight edges, subdivided apart, leave cracks of up to some 2 cm against the curve at their seams (the
            // asphalt's edge under the line among them), which a sample falls through.
            double? Highest(OmsiBuiltSurface of, double s, double t)
            {
                foreach (var distance in new[] { 0.0, 0.005, 0.01, 0.02, 0.03 })
                {
                    double? found = null;
                    foreach (var direction in distance == 0.0 ? new[] { 1.0 } : new[] { -1.0, 1.0 })
                    {
                        frame.ToLocal(s, sigma * (t + direction * distance), out var x, out var y);
                        var each = of.NearestBelow(x, y, 1e6, 1e6);
                        if (each.HasValue && (!found.HasValue || each.Value > found.Value))
                            found = each;
                    }
                    if (found.HasValue)
                        return found;
                }
                return null;
            }

            double up = UpStation(built), down = DownStation(built);
            var lowest = double.MaxValue;
            var overTheMouth = 0;
            for (var s = 0.25; s < frame.Length - 0.25; s += 0.25)
                for (var t = low + 0.02; t <= high - 0.02 + 1e-9; t += 0.01)
                {
                    var where = "at s " + s.ToString("0.00") + ", t " + t.ToString("0.000");
                    var lineHeight = Highest(line, s, t);
                    Assert.IsTrue(lineHeight.HasValue, where + " the edge line runs on");
                    var under = Highest(surface, s, t);
                    Assert.IsTrue(under.HasValue, where + " a surface lies under the line");
                    lowest = Math.Min(lowest, lineHeight.Value - under.Value);
                    Assert.GreaterOrEqual(lineHeight.Value - under.Value, 0.01, where + " the line lies above the surfaces under it");
                    if (s > up && s < down)
                        overTheMouth++;
                }
            Assert.Greater(overTheMouth, 50, "over the mouth");
            Assert.Less(lowest, 0.05, "measured against the surface right under the line");
        }

        // ---- Only past a verge does the edge move to the asphalt (review of 5dc205a) ----

        private const string ParkingRight = "walk 2 | drive 3.5 back | drive 3.5 right=none | parking 2 | walk 2";
        private const string ParkingLeft = "walk 2 | parking 2 right=none | drive 3.5 back | drive 3.5 | walk 2";
        private const string BikeLaneRight = "walk 2 | drive 3.5 back | drive 3.5 right=none | bike 2 | walk 2";
        private const string BikeLaneLeft = "walk 2 | bike 2 right=none | drive 3.5 back | drive 3.5 | walk 2";

        [TestCase(ParkingRight, OmsiRoadPieceSide.Right, 90.0, 0.0)]
        [TestCase(ParkingLeft, OmsiRoadPieceSide.Left, 79.0, -150.0)]
        [TestCase(BikeLaneRight, OmsiRoadPieceSide.Right, 107.0, 150.0)]
        [TestCase(BikeLaneLeft, OmsiRoadPieceSide.Left, 90.0, 0.0)]
        public void BeforeParkingOrACycleLaneAtCarriagewayHeightThePlacesStayAsBefore(string main, OmsiRoadPieceSide side, double angle, double radius)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var model = Build(main, VergeSide, Piece(10, 90, 40, side, angle), Spline(100, radius));
            var layers = model.MainLayers.SideOf((int)sigma);
            Assert.IsTrue(layers.Exists(layer => (layer.Kind == OmsiLayerKind.Parking || layer.Kind == OmsiLayerKind.CyclePath) &&
                                                 Math.Abs(layer.Height - model.MainLayers.Layers.Single(each => each.Kind == OmsiLayerKind.Carriageway).Height) < 0.001),
                "parking or a cycle lane at carriageway height beside the asphalt");

            // The places across are those of the profile, as before the edge could move (5cd619e): the edge on the mouth's side stays at
            // the kerb.
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var before = OmsiJunctionMarkings.Across(model.MainShown, OmsiProfileSections.Of(model.MainShown));
            var places = frame.Places(1);
            Assert.AreEqual(before.Count, places.Count);
            for (var index = 0; index < places.Count; index++)
            {
                Assert.AreEqual(before[index].Key, places[index].Lateral, 1e-9, "place " + index);
                Assert.AreEqual(before[index].Value, places[index].Kind, "place " + index);
            }
            var outer = sigma > 0.0 ? places.Count - 1 : 0;
            Assert.Greater(sigma * places[outer].Lateral, OmsiRoadPieceMarkings.MouthEdge(model.MainShown, model.MainLayers, sigma) + 1.0,
                "the outer edge lies beyond the parking or cycle lane");
        }

        // ---- A broken edge line laid on the edge for a line just inside it (review of 0b621c1) ----

        /// <summary>
        /// The lined street with its edge line on the right moved out to 3.19 to 3.25 m, its middle 3 cm inside the carriageway's edge
        /// (3.25 m): within <c>SamePlace</c> of the edge, so the frame keeps no place of its own for the line and the broken edge line
        /// goes onto the edge's anchors.
        /// </summary>
        private static byte[] LineJustInsideTheEdge()
        {
            var text = OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(LinedStreet)).Sli;
            const string from = "[profilepnt]\r\n2.990\r\n0.120\r\n";
            const string to = "[profilepnt]\r\n3.110\r\n0.120\r\n";
            Assert.AreEqual(1, CountOf(text, from));
            Assert.AreEqual(1, CountOf(text, to));
            text = text.Replace(from, "[profilepnt]\r\n3.190\r\n0.120\r\n").Replace(to, "[profilepnt]\r\n3.250\r\n0.120\r\n");
            return OmsiTextFile.Encode(text, OmsiTextEncoding.Windows1252);
        }

        private static int CountOf(string text, string part)
        {
            var count = 0;
            for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
                count++;
            return count;
        }

        [Test]
        public void ForALineJustInsideTheEdgeTheGiveWayLineStaysBehindTheBrokenEdgeLineLaidOnTheEdge()
        {
            foreach (var angle in new[] { 45.0, 90.0, 135.0 })
                foreach (var radius in new[] { 0.0, 150.0, -150.0 })
                {
                    var where = angle + "°, R " + radius;
                    var model = OmsiRoadPieceGenerator.Build(Piece(10, 90, 40, OmsiRoadPieceSide.Right, angle), LineJustInsideTheEdge(), Sli(NarrowSide),
                        Spline(100, radius), null, "Test piece");
                    Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
                    var frame = OmsiRoadPieceMarkingFrame.Of(model);
                    var strips = OmsiRoadPieceMarkings.EdgeLineStrips(model.MainShown, model.MainLayers, OmsiRoadPieceSide.Right);
                    Assert.AreEqual(1, strips.Count, where);
                    Assert.IsFalse(frame.Places(1).Any(place => Math.Abs(place.Lateral - 3.22) < 0.01), where + ": no place of the line's own");

                    var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
                    Assert.IsTrue(suggestion.CutEdgeLine, where);
                    var broken = Lines(suggestion, OmsiMarkingStyle.BrokenEdgeLine).Single();
                    Assert.AreEqual(3.25, Anchor(frame, broken.To).Lateral, Centimetre, where + ": on the edge's anchors");
                    var gap = GapBehindEdgeLine(model, suggestion, OmsiRoadPieceSide.Right);
                    Assert.GreaterOrEqual(gap, -0.001, where + ": the give-way line does not lie on the broken edge line");
                    Assert.LessOrEqual(gap, 0.11, where + ": the give-way line starts right behind it");
                }
        }

        // ---- A verge at carriageway height (#926) ----

        /// <summary>As piece #926 in Bremenhaven_Cuxland: a green verge at carriageway height between the asphalt (to 2.25 m) and the kerb (4.75 m).</summary>
        private const string VergeRight = "walk 2 | drive 3.5 back | drive 3.5 right=none | shoulder 2.5 | walk 2";

        /// <summary>The same mirrored, as piece #922.</summary>
        private const string VergeLeft = "walk 2 | shoulder 2.5 right=none | drive 3.5 back | drive 3.5 | walk 2";

        private const string VergeSide = "walk 2 | drive 2.5 back | drive 2.5 | walk 2";

        [TestCase(OmsiRoadPieceSide.Right, 107.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Left, 79.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Right, 107.0, 150.0)]
        [TestCase(OmsiRoadPieceSide.Left, 79.0, -150.0)]
        public void BeforeAVergeAtCarriagewayHeightTheBrokenEdgeLineLiesOnTheAsphaltsEdge(OmsiRoadPieceSide side, double angle, double radius)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var main = side == OmsiRoadPieceSide.Right ? VergeRight : VergeLeft;
            var model = Build(main, VergeSide, Piece(10, 90, 40, side, angle), Spline(100, radius));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            Assert.AreEqual(2.25, OmsiRoadPieceMarkings.MouthEdge(model.MainShown, model.MainLayers, sigma), Centimetre, "the asphalt's edge");

            // The places across keep their number, kinds and order; only the edge on the mouth's side moves in from the kerb to the asphalt.
            var before = OmsiJunctionMarkings.Across(model.MainShown, OmsiProfileSections.Of(model.MainShown));
            var places = frame.Places(1);
            Assert.AreEqual(before.Count, places.Count);
            CollectionAssert.AreEqual(before.Select(place => place.Value), places.Select(place => place.Kind));
            var outer = sigma > 0.0 ? places.Count - 1 : 0;
            for (var index = 0; index < places.Count; index++)
                Assert.AreEqual(index == outer ? sigma * 2.25 : before[index].Key, places[index].Lateral, Centimetre, "place " + index);
            Assert.AreEqual(sigma * 4.75, before[outer].Key, Centimetre, "before, the kerb behind the verge");
            for (var arm = 0; arm < 2; arm++)
                for (var row = 0; row < 2; row++)
                    CollectionAssert.AreEqual(Enumerable.Range(0, places.Count),
                        frame.ArmAnchors.Where(anchor => anchor.Arm == arm && anchor.Row == row).Select(anchor => anchor.Index), "arm " + arm + ", row " + row);

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            CollectionAssert.IsEmpty(suggestion.Warnings, "a broken edge line is suggested");
            Assert.IsFalse(suggestion.CutEdgeLine, "the profile has no edge line of its own");
            Assert.AreEqual(1, Lines(suggestion, OmsiMarkingStyle.GiveWayLine).Count);
            AssertBrokenEdgeLine(model, frame, suggestion, sigma * 2.25);
        }

        // ---- The give-way line right behind the edge line (review of 5cd619e, hand test E7/E8 at #926) ----

        /// <summary>The farthest (or nearest) a line's strip reaches out from the main road, in t as seen on the mouth's side, its width beside its path.</summary>
        private static double StripReach(OmsiRoadPieceModel model, IOmsiMarkingFrame frame, OmsiMarkingLine line, double sigma, bool farthest)
        {
            var path = OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line);
            var half = OmsiMarkingStyleInfo.Of(line.Style).Width / 2.0;
            var reach = farthest ? double.MinValue : double.MaxValue;
            for (var index = 1; index < path.Count; index++)
            {
                var dx = path[index][0] - path[index - 1][0];
                var dy = path[index][1] - path[index - 1][1];
                var length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-9)
                    continue;
                for (var step = 0; step <= 20; step++)
                {
                    var x = path[index - 1][0] + dx * step / 20.0;
                    var y = path[index - 1][1] + dy * step / 20.0;
                    foreach (var side in new[] { -1.0, 1.0 })
                    {
                        var t = sigma * TOf(model, x + dy / length * half * side, y - dx / length * half * side);
                        reach = farthest ? Math.Max(reach, t) : Math.Min(reach, t);
                    }
                }
            }
            return reach;
        }

        /// <summary>How far the give-way line's near edge lies beyond the far edge of the broken edge line, or of the profile's edge line where it is kept.</summary>
        private static double GapBehindEdgeLine(OmsiRoadPieceModel model, OmsiPieceMarkingSuggestion suggestion, OmsiRoadPieceSide side)
        {
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var giveWay = StripReach(model, frame, Lines(suggestion, OmsiMarkingStyle.GiveWayLine).Single(), sigma, false);
            var broken = Lines(suggestion, OmsiMarkingStyle.BrokenEdgeLine);
            double edgeLine;
            if (broken.Count == 1)
                edgeLine = StripReach(model, frame, broken[0], sigma, true);
            else
            {
                var strips = OmsiRoadPieceMarkings.EdgeLineStrips(model.MainShown, model.MainLayers, side);
                Assert.IsNotEmpty(strips, "without a broken edge line the profile's own edge line runs across the mouth");
                edgeLine = strips.SelectMany(strip => model.MainShown.Strips[strip].Points).Max(point => sigma * point.X);
            }
            return giveWay - edgeLine;
        }

        private static IEnumerable<(OmsiRoadPieceSide side, double angle, double radius)> Mouths()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
                foreach (var angle in new[] { 45.0, 90.0, 135.0 })
                    foreach (var radius in new[] { 0.0, 150.0, -150.0 })
                        yield return (side, angle, radius);
        }

        [TestCase("verge")]
        [TestCase("lined")]
        [TestCase("lined, kept")]
        [TestCase("plain")]
        public void TheGiveWayLineLiesRightBehindTheEdgeLineAndNotOnIt(string profile)
        {
            foreach (var (side, angle, radius) in Mouths())
            {
                var where = profile + ", " + side + ", " + angle + "°, R " + radius;
                var main = profile == "verge" ? (side == OmsiRoadPieceSide.Right ? VergeRight : VergeLeft) : profile == "plain" ? Street : LinedStreet;
                var model = Build(main, profile == "verge" ? VergeSide : NarrowSide, Piece(10, 90, 40, side, angle), Spline(100, radius));
                var options = new OmsiPieceMarkingOptions { CutEdgeLine = profile == "lined, kept" ? false : (bool?)null };
                var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, options);
                Assert.AreEqual(profile == "lined, kept" ? 0 : 1, Lines(suggestion, OmsiMarkingStyle.BrokenEdgeLine).Count, where);
                // To the millimetre: on a bend the give-way strip's corners turn a hair against the main road's course. Up to 0.11 m:
                // the profile's kept edge line (0.12 m) ends 0.065 m before the broken line would, and on the inner side of a bend the
                // chord bows out by its sagitta.
                var gap = GapBehindEdgeLine(model, suggestion, side);
                Assert.GreaterOrEqual(gap, -0.001, where + ": the give-way line does not lie on the edge line");
                Assert.LessOrEqual(gap, 0.11, where + ": the give-way line starts right behind the edge line");
            }
        }

        [Test]
        public void A1WithACycleCrossingTheGiveWayLineStaysBehindItAndOffTheEdgeLine()
        {
            foreach (var (side, angle, radius) in Mouths())
            {
                var where = side + ", " + angle + "°, R " + radius;
                var main = side == OmsiRoadPieceSide.Right ? CycleStreet : LeftCycleStreet;
                var model = Build(main, NarrowSide, Piece(10, 90, 40, side, angle), Spline(100, radius));
                var frame = OmsiRoadPieceMarkingFrame.Of(model);
                var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
                Assert.AreEqual(2, Lines(suggestion, OmsiMarkingStyle.CycleCrossing).Count, where);
                Assert.Greater(GapBehindEdgeLine(model, suggestion, side), 1.0, where + ": the cycle crossing lies between them");
                // The row keeps its clearance behind the crossing as before, 0.25 m beyond its outer edge.
                var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised && !shape.IsLine);
                var outer = band.Points.Max(point => sigma * point.T);
                foreach (var anchor in frame.ArmAnchors.Where(each => each.Arm == 2 && each.Row == 1))
                    Assert.AreEqual(outer + OmsiRoadPieceMarkingFrame.CycleCrossingClearance, sigma * TOf(model, anchor.X, anchor.Y), Centimetre, where);
            }
        }

        [Test]
        public void TheEdgeMovesToTheAsphaltOnlyWhereNoOtherPlaceLiesAtOrBeyondIt()
        {
            List<KeyValuePair<double, string>> Places(params object[] pairs)
            {
                var list = new List<KeyValuePair<double, string>>();
                for (var index = 0; index < pairs.Length; index += 2)
                    list.Add(new KeyValuePair<double, string>(Convert.ToDouble(pairs[index]), (string)pairs[index + 1]));
                return list;
            }

            var vergeRight = OmsiCrossSectionLayers.Classify(Sli(VergeRight), MainPath, false);
            var vergeLeft = OmsiCrossSectionLayers.Classify(Sli(VergeLeft), MainPath, false);
            var right = Places(-3.5, "edge", 0.0, "lane", 4.75, "edge");
            OmsiRoadPieceMarkingFrame.EdgeOnAsphalt(right, 1.0, 2.25, vergeRight);
            CollectionAssert.AreEqual(Places(-3.5, "edge", 0.0, "lane", 2.25, "edge"), right);
            var left = Places(-4.75, "edge", 0.0, "lane", 3.5, "edge");
            OmsiRoadPieceMarkingFrame.EdgeOnAsphalt(left, -1.0, 2.25, vergeLeft);
            CollectionAssert.AreEqual(Places(-2.25, "edge", 0.0, "lane", 3.5, "edge"), left);

            // Parking or a cycle lane between the asphalt and the kerb, the other side's verge, or no layers at all: the edge stays.
            foreach (var layers in new[]
                     {
                         OmsiCrossSectionLayers.Classify(Sli(ParkingRight), MainPath, false), OmsiCrossSectionLayers.Classify(Sli(BikeLaneRight), MainPath, false),
                         vergeLeft, null
                     })
            {
                var stays = Places(-3.5, "edge", 0.0, "lane", 4.75, "edge");
                OmsiRoadPieceMarkingFrame.EdgeOnAsphalt(stays, 1.0, 2.25, layers);
                CollectionAssert.AreEqual(Places(-3.5, "edge", 0.0, "lane", 4.75, "edge"), stays);
            }

            // A line on the asphalt's edge already marks it; a place between the asphalt and the kerb would change the order: both stay.
            foreach (var unchanged in new[] { Places(-3.5, "edge", 2.25, "line", 6.75, "edge"), Places(-3.5, "edge", 3.0, "lane", 4.75, "edge"),
                         Places(-3.5, "edge", 0.0, "lane", 2.25, "edge"), Places(-3.5, "edge", 2.27, "edge") })
            {
                var copy = new List<KeyValuePair<double, string>>(unchanged);
                OmsiRoadPieceMarkingFrame.EdgeOnAsphalt(copy, 1.0, 2.25, vergeRight);
                CollectionAssert.AreEqual(unchanged, copy);
            }
        }

        [Test]
        public void CuttingAPieceWithoutAnEdgeLineOfItsOwnChangesOnlyTheToken()
        {
            var keep = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 70);
            var cut = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 70);
            cut.Mouths[0].CutsEdgeLine = true;
            var kept = Build(Street, NarrowSide, keep, Spline(100, 150));
            var cutModel = Build(Street, NarrowSide, cut, Spline(100, 150));
            Assert.AreEqual(kept.Generated.Model, cutModel.Generated.Model);
            Assert.AreEqual(kept.Generated.Sco.Replace("length=auto\r\n", "length=auto edgeline=cut\r\n"), cutModel.Generated.Sco);
        }

        [Test]
        public void KeepingTheEdgeLineLeavesTheBrokenEdgeLineOut()
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = false });
            Assert.IsFalse(suggestion.CutEdgeLine);
            Assert.IsEmpty(Lines(suggestion, OmsiMarkingStyle.BrokenEdgeLine));
            Assert.AreEqual(1, Lines(suggestion, OmsiMarkingStyle.GiveWayLine).Count);
        }

        [Test]
        public void WithoutAnchorsOnTheEdgeLineTheBrokenEdgeLineFallsBackToTheEdgeAndWithoutAnyTheEdgeLineIsKept()
        {
            // Arm 0 leaves the piece against s, so the mouth's side at t lies at lateral -t there and at t on arm 1.
            var anchors = new List<OmsiMarkingAnchor>
            {
                RowAnchor(0, 1, 0, -3.25), RowAnchor(0, 1, 1, -3.05), RowAnchor(1, 1, 0, 3.25), RowAnchor(1, 1, 1, 3.05)
            };
            var lines = new List<OmsiMarkingLine>();
            var warnings = new List<string>();
            Assert.IsTrue(OmsiRoadPieceMarkings.LayBrokenEdgeLine(anchors, 3.05, 3.25, lines, warnings), "on the profile's own line, cut");
            Assert.AreEqual(new[] { "0.1.1", "1.1.1" }, new[] { lines.Single().From, lines.Single().To });
            Assert.AreEqual(OmsiMarkingStyle.BrokenEdgeLine, lines.Single().Style);

            // Arm 1 has no anchor on the profile's line: the carriageway's edge, the profile's line still cut under it.
            var edgeOnly = anchors.Where(anchor => !(anchor.Arm == 1 && anchor.Index == 1)).ToList();
            lines.Clear();
            Assert.IsTrue(OmsiRoadPieceMarkings.LayBrokenEdgeLine(edgeOnly, 3.05, 3.25, lines, warnings));
            Assert.AreEqual(new[] { "0.1.0", "1.1.0" }, new[] { lines.Single().From, lines.Single().To });
            CollectionAssert.IsEmpty(warnings);

            // Without an edge line of its own the piece cuts nothing.
            lines.Clear();
            Assert.IsFalse(OmsiRoadPieceMarkings.LayBrokenEdgeLine(anchors, null, 3.25, lines, warnings));
            Assert.AreEqual("0.1.0", lines.Single().From);

            // Neither place on both arms: no broken edge line, and the profile's edge line is kept rather than leave a gap.
            var none = anchors.Where(anchor => anchor.Arm == 0).ToList();
            lines.Clear();
            Assert.IsFalse(OmsiRoadPieceMarkings.LayBrokenEdgeLine(none, 3.05, 3.25, lines, warnings));
            CollectionAssert.IsEmpty(lines);
            CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.NoEdgeAnchorWarning }, warnings);
        }

        // ---- Foreign profiles ----

        /// <summary>A grey 64 × 16 BMP; with <paramref name="lined"/> white columns at both edges, as an edge line painted into the asphalt.</summary>
        private static byte[] Texture(bool lined)
        {
            const int width = 64, height = 16;
            var pixels = new byte[width * height * 3];
            for (var row = 0; row < height; row++)
                for (var column = 0; column < width; column++)
                {
                    var value = 60 + (row * 7 + column * 13) % 17;
                    if (lined && (column < 3 || column >= width - 3))
                        value = 235;
                    var at = (row * width + column) * 3;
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
                writer.Write(width);
                writer.Write(height);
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

        [Test]
        public void AnEdgeLinePaintedIntoTheTextureCannotBeCutAndIsReported()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
                foreach (var lined in new[] { true, false })
                {
                    var texture = Texture(lined);
                    var model = Build(ForeignStreet, NarrowSide, Piece(10, 90, 40, side, 90), Spline(100),
                        path => string.Equals(path, ForeignPath, StringComparison.OrdinalIgnoreCase) ? texture : null);
                    var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
                    Assert.IsFalse(suggestion.CutEdgeLine);
                    if (lined)
                        CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.TextureEdgeLineWarning }, suggestion.Warnings, side.ToString());
                    else
                        CollectionAssert.IsEmpty(suggestion.Warnings, side.ToString());
                    // The broken edge line lies on the carriageway's edge all the same.
                    AssertBrokenEdgeLine(model, OmsiRoadPieceMarkingFrame.Of(model), suggestion, side == OmsiRoadPieceSide.Right ? 3.25 : -3.25);
                }
        }

        // ---- What Auto keeps ----

        [Test]
        public void AutoReplacesTheLinesAndKeepsPointsArrowsAndAreasWhoseCornersStay()
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var current = new OmsiMarkingSet();
            current.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 12, Across = -1.5 });
            current.UnreadPointEntries.Add("p9 7 1 1");
            current.Lines.Add(new OmsiMarkingLine { From = "p0", To = "1.1.2", Style = OmsiMarkingStyle.LaneBoundary });
            current.Lines.Add(new OmsiMarkingLine { From = "0.0.2", To = "1.0.2", Style = OmsiMarkingStyle.LaneLine });
            current.Lines.Add(new OmsiMarkingLine { From = "0.0.1", To = "1.0.1", Style = OmsiMarkingStyle.EdgeLine });
            var kept = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            kept.Corners.AddRange(new[] { "1.1.2", "1.0.2", "p0" });
            current.Areas.Add(kept);
            // A corner where two lines crossed that are replaced: it goes.
            var gone = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            gone.Corners.AddRange(new[] { "1.1.2", "1.0.2", "x0.0.2~1.0.2~0.1.0~1.1.4~0" });
            current.Areas.Add(gone);
            current.Arrows.Add(new OmsiMarkingArrow { From = "1.1.2", To = "1.1.3", Kind = OmsiMarkingArrowKind.Straight });
            var before = string.Join("\n", current.WriteLines(OmsiMarkingPrefixes.Piece));

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, current, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Both });
            Assert.AreEqual(before, string.Join("\n", current.WriteLines(OmsiMarkingPrefixes.Piece)), "the current set is not changed");
            Assert.AreEqual(3, suggestion.ReplacedLines);
            Assert.AreEqual(1, suggestion.RemovedAreas);
            var set = suggestion.Markings;
            CollectionAssert.AreEqual(new[] { OmsiMarkingStyle.GiveWayLine, OmsiMarkingStyle.SharkTeeth, OmsiMarkingStyle.BrokenEdgeLine }, set.Lines.Select(line => line.Style));
            Assert.IsFalse(set.Lines.Any(line => line.From == "p0" || line.To == "p0"), "the line at the point went with the lines replaced");
            Assert.AreEqual("p0", set.Points.Single().Key);
            CollectionAssert.AreEqual(new[] { "p9 7 1 1" }, set.UnreadPointEntries);
            CollectionAssert.AreEqual(kept.Corners, set.Areas.Single().Corners);
            Assert.AreEqual("1.1.2", set.Arrows.Single().From);
            Assert.Throws<ArgumentNullException>(() => OmsiRoadPieceMarkings.Suggest(null, current));
        }

        // ---- What the panel starts with ----

        [Test]
        public void ARedCycleCrossingSetEarlierPresetsTheSwitchSoAutoKeepsIt()
        {
            var definition = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(CycleStreet, NarrowSide, definition, Spline(100));
            var red = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { RedCycleCrossing = true });
            var white = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions());

            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(model, red.Markings).RedCycleCrossing);
            Assert.IsFalse(OmsiRoadPieceMarkings.DefaultOptions(model, white.Markings).RedCycleCrossing);
            Assert.IsFalse(OmsiRoadPieceMarkings.DefaultOptions(model, null).RedCycleCrossing);

            // Auto with the preset switch leaves the red area as it is, and one that lies elsewhere does not turn the switch on.
            var again = OmsiRoadPieceMarkings.Suggest(model, red.Markings, OmsiRoadPieceMarkings.DefaultOptions(model, red.Markings));
            Assert.AreEqual(1, again.Markings.Areas.Count(area => area.Fill == OmsiMarkingFill.Red));
            Assert.AreEqual(0, again.RemovedAreas);
            var elsewhere = white.Markings.Copy();
            var patch = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red };
            patch.Corners.AddRange(new[] { "0.0.1", "0.0.2", "1.0.2" });
            elsewhere.Areas.Add(patch);
            Assert.IsFalse(OmsiRoadPieceMarkings.DefaultOptions(model, elsewhere).RedCycleCrossing);
        }

        [Test]
        public void TheEdgeLineSwitchStartsFromTheStoredChoiceAndNeverIsUnset()
        {
            var lined = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(LinedStreet, NarrowSide, lined, Spline(100));
            Assert.IsTrue(OmsiRoadPieceMarkings.HasProfileEdgeLine(model));

            // Never marked: cut where the profile has an edge line of its own.
            var fresh = OmsiRoadPieceMarkings.DefaultOptions(model, null);
            Assert.IsTrue(fresh.CutEdgeLine.HasValue);
            Assert.IsTrue(fresh.CutEdgeLine.Value);
            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(model, new OmsiMarkingSet()).CutEdgeLine.Value);

            // Marked with the line kept: it stays kept.
            var kept = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = false });
            var keptModel = BuildWith(LinedStreet, NarrowSide, lined, Spline(100), kept);
            var keptOptions = OmsiRoadPieceMarkings.DefaultOptions(keptModel, kept.Markings);
            Assert.IsTrue(keptOptions.CutEdgeLine.HasValue);
            Assert.IsFalse(keptOptions.CutEdgeLine.Value);

            // Marked with the line cut: it stays cut, with or without lines left.
            var cut = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = true });
            var cutModel = BuildWith(LinedStreet, NarrowSide, lined, Spline(100), cut);
            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(cutModel, cut.Markings).CutEdgeLine.Value);
            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(cutModel, null).CutEdgeLine.Value);

            // The option the panel hands back is what the build uses: a kept line stays kept through Auto.
            var again = OmsiRoadPieceMarkings.Suggest(keptModel, kept.Markings, keptOptions);
            Assert.IsFalse(again.CutEdgeLine);
            Assert.IsEmpty(Lines(again, OmsiMarkingStyle.BrokenEdgeLine));
        }

        [Test]
        public void ALineDrawnByHandAtAPieceNeverMarkedLeavesTheEdgeLineSwitchWhereItStarted()
        {
            var lined = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(LinedStreet, NarrowSide, lined, Spline(100));
            var fresh = OmsiRoadPieceMarkings.DefaultOptions(model, null);
            Assert.AreEqual(true, fresh.CutEdgeLine);

            // A line set by hand writes no edge line choice, so the piece read again starts the switch as it did before the line.
            var anchors = new List<OmsiMarkingAnchor>(OmsiRoadPieceMarkingFrame.Of(model).ArmAnchors);
            var byHand = new OmsiMarkingSet();
            byHand.Lines.Add(new OmsiMarkingLine { From = anchors[0].Key, To = anchors[1].Key, Style = OmsiMarkingStyle.LaneLine });
            var again = OmsiRoadPieceDefinition.Parse(lined.Write());
            again.SetMarkings(byHand);
            Assert.IsNull(again.Mouths[0].CutsEdgeLine);
            var reloaded = Build(LinedStreet, NarrowSide, OmsiRoadPieceDefinition.Parse(again.Write()), Spline(100));
            Assert.IsNull(reloaded.Mouth.CutsEdgeLine);
            Assert.AreEqual(true, OmsiRoadPieceMarkings.DefaultOptions(reloaded, byHand).CutEdgeLine);
        }

        [Test]
        public void TheSharedFrameOfAPieceIsMadeOnceAndServesTheSuggestionAndThePreset()
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var first = OmsiRoadPieceMarkingFrame.Shared(model);
            Assert.IsNotNull(first);
            Assert.AreSame(first, OmsiRoadPieceMarkingFrame.Shared(model));
            Assert.AreNotSame(first, OmsiRoadPieceMarkingFrame.Of(model), "Of lays out a frame anew");

            OmsiRoadPieceMarkings.DefaultOptions(model, null);
            OmsiRoadPieceMarkings.Suggest(model, null);
            Assert.AreSame(first, OmsiRoadPieceMarkingFrame.Shared(model), "neither made another frame");
            Assert.IsNull(OmsiRoadPieceMarkingFrame.Shared(null));
        }

        [Test]
        public void AKeptEdgeLineStaysKeptWhenEveryLineIsDeletedAfterwards()
        {
            var lined = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(LinedStreet, NarrowSide, lined, Spline(100));
            var kept = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = false });
            var keptModel = BuildWith(LinedStreet, NarrowSide, lined, Spline(100), kept);
            Assert.AreEqual(false, keptModel.Mouth.CutsEdgeLine);
            var noLines = kept.Markings.Copy();
            noLines.Lines.Clear();
            Assert.AreEqual(false, OmsiRoadPieceMarkings.DefaultOptions(keptModel, noLines).CutEdgeLine, "kept on purpose, not read as never chosen");
            Assert.AreEqual(false, OmsiRoadPieceMarkings.DefaultOptions(keptModel, null).CutEdgeLine);
        }

        [Test]
        public void AProfileWithoutAnEdgeLineOfItsOwnStartsWithTheEdgeLineKept()
        {
            var model = Build(Street, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            Assert.IsFalse(OmsiRoadPieceMarkings.HasProfileEdgeLine(model));
            var options = OmsiRoadPieceMarkings.DefaultOptions(model, null, OmsiGiveWayMarking.Both);
            Assert.AreEqual(OmsiGiveWayMarking.Both, options.GiveWay);
            Assert.IsTrue(options.CutEdgeLine.HasValue);
            Assert.IsFalse(options.CutEdgeLine.Value);
        }

        [Test]
        public void AutoNeedsABuiltPiece()
        {
            var model = OmsiRoadPieceGenerator.Build(Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Sli(Street), Sli(NarrowSide), Spline(100));
            model.Errors.Add("broken");
            Assert.Throws<ArgumentException>(() => OmsiRoadPieceMarkings.Suggest(model, null));
            Assert.Throws<ArgumentException>(() => OmsiRoadPieceMarkings.DefaultOptions(model, null));
            Assert.Throws<ArgumentNullException>(() => OmsiRoadPieceMarkings.DefaultOptions(null, null));
        }
    }
}
