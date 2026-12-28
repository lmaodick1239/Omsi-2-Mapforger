using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The geometry of a road piece with one mouth (ADR 106, M1 step 4) on synthetic profiles modelled on the owner's cases A1 to A3:
    /// corners, the main layers' behaviour at the corners, the arm ending in the side road's cross-section, the mouth's outline and
    /// the frame matching the main spline at the piece's ends.
    /// </summary>
    public sealed class OmsiRoadPieceLayoutTests
    {
        private const string Hedge = "row=\"Sceneryobjects\\Test\\Hedge_long.sco\"";

        /// <summary>A1 main road: sidewalk, carriageway, then verge, cycle path and a hedge on the right.</summary>
        internal const string A1Main = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 1.5 | bike 2 | shoulder 1 " + Hedge;

        /// <summary>A narrow side road without sidewalks.</summary>
        internal const string NarrowSide = "drive 2.75 back | drive 2.75";

        /// <summary>A street with sidewalks on both sides.</summary>
        internal const string Street = "walk 2.5 | drive 3.25 back | drive 3.25 | walk 2.5";

        /// <summary>A2 side road: wider, with sidewalks.</summary>
        internal const string WideSide = "walk 2 | drive 3.5 back | drive 3.5 | walk 2";

        /// <summary>A shared surface: no kerbs, no sidewalks.</summary>
        internal const string SharedSurface = "drive 3 back | drive 3";

        internal static OmsiCrossSectionLayers Layers(string description, bool mirrored = false)
        {
            var sli = OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
            return OmsiCrossSectionLayers.Classify(sli, @"Splines\Test\Road.sli", mirrored);
        }

        internal static OmsiSplineRecord Spline(double length, double radius = 0.0, double gradientStart = 0.0, double gradientEnd = 0.0, double cantStart = 0.0,
            double cantEnd = 0.0)
        {
            return new OmsiSplineRecord
            {
                LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = length, RadiusMeters = radius,
                GradientStartPercent = gradientStart, GradientEndPercent = gradientEnd, CantStartPercent = cantStart, CantEndPercent = cantEnd
            };
        }

        internal static OmsiRoadPieceDefinition Piece(double start, double end, double station, OmsiRoadPieceSide side, double angle)
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = @"Splines\Test\Main.sli", StartStation = start, EndStation = end };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = station, Side = side, AngleDegrees = angle, ProfilePath = @"Splines\Test\Side.sli" });
            return definition;
        }

        internal static OmsiRoadPieceLayout A1(OmsiRoadPieceSide side = OmsiRoadPieceSide.Right)
        {
            return OmsiRoadPieceLayout.Build(Piece(10, 90, 40, side, 60), Layers(A1Main), Layers(NarrowSide), Spline(100));
        }

        internal static OmsiRoadPieceLayout A2(double angle = 35)
        {
            return OmsiRoadPieceLayout.Build(Piece(0, 160, 60, OmsiRoadPieceSide.Right, angle), Layers(Street), Layers(WideSide), Spline(200));
        }

        /// <summary>A3: the main road in a 150 m curve with gradient and cant, its sidewalk running across a shared-surface side road.</summary>
        internal static OmsiRoadPieceLayout A3(OmsiRoadPieceSide side, out OmsiSplineRecord spline, out OmsiCrossSectionLayers main)
        {
            spline = Spline(120, 150, 3, 5, 2.5, 1.5);
            main = Layers(Street);
            var definition = Piece(20, 80, 30, side, 80);
            var mouthSide = side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide;
            var sidewalk = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            return OmsiRoadPieceLayout.Build(definition, main, Layers(SharedSurface), spline);
        }

        private static void AssertBuilt(OmsiRoadPieceLayout layout)
        {
            Assert.IsTrue(layout.IsBuilt, string.Join(Environment.NewLine, layout.Errors));
        }

        private static IEnumerable<OmsiRoadPieceShape> Main(OmsiRoadPieceLayout layout, OmsiLayerKind kind)
        {
            return layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.Kind == kind);
        }

        private static double TriangleArea(OmsiPiecePoint a, OmsiPiecePoint b, OmsiPiecePoint c)
        {
            return 0.5 * ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
        }

        /// <summary>Every ring is simple and counter-clockwise, and its ear clipping covers exactly its area.</summary>
        private static void AssertValidPolygons(OmsiRoadPieceLayout layout)
        {
            foreach (var shape in layout.Shapes.Where(shape => !shape.IsLine))
            {
                Assert.IsTrue(OmsiRoadPieceLayout.IsSimple(shape.Points), shape + " crosses itself");
                var area = OmsiRoadPieceLayout.SignedArea(shape.Points);
                Assert.Greater(area, 0.0, shape + " is not counter-clockwise");
                var triangles = OmsiRoadPieceLayout.Triangulate(shape.Points);
                Assert.AreEqual(shape.Points.Count - 2, triangles.Count, shape + ": ear clipping stopped early");
                var sum = triangles.Sum(triangle => Math.Abs(TriangleArea(shape.Points[triangle[0]], shape.Points[triangle[1]], shape.Points[triangle[2]])));
                Assert.AreEqual(area, sum, Math.Max(1e-6, area * 1e-9), shape + ": triangles do not cover the area");
            }
            var mouth = layout.MouthSurface;
            Assert.IsNotNull(mouth);
            Assert.AreEqual(mouth.Points.Count - 2, layout.MouthTriangles.Count);
            foreach (var triangle in layout.MouthTriangles)
                Assert.Greater(TriangleArea(mouth.Points[triangle[0]], mouth.Points[triangle[1]], mouth.Points[triangle[2]]), -1e-12);
        }

        /// <summary>The corners leave the main edge along it (a taper: see <see cref="AssertTaper"/>), turn without a kink and meet the side carriageway's edge along the arm.</summary>
        private static void AssertSmoothCorners(OmsiRoadPieceLayout layout)
        {
            var frame = layout.Frame;
            foreach (var corner in layout.Corners)
            {
                if (corner.Kind == OmsiRoadPieceCornerKind.Taper)
                {
                    AssertTaper(layout, corner);
                    continue;
                }
                var first = corner.Curve[0];
                frame.ToLocal(first.S - 0.001, first.T, out var x0, out var y0);
                frame.ToLocal(first.S + 0.001, first.T, out var x1, out var y1);
                var along = Math.Atan2(y1 - y0, x1 - x0);
                var expected = corner.Upstream ? along : along + Math.PI;
                Assert.AreEqual(0.0, Angle(corner.Headings[0] - expected), 1e-4, "corner leaves the main edge along it");
                var armHeading = Math.Atan2(layout.Arm.DirectionY, layout.Arm.DirectionX);
                Assert.AreEqual(0.0, Angle(corner.Headings[corner.Headings.Count - 1] - armHeading), 1e-9, "corner ends along the arm");
                var smallest = Math.Max(Math.Min(corner.Radius, corner.FlareRadius), 0.01);
                for (var index = 1; index < corner.Curve.Count; index++)
                {
                    var a = corner.Curve[index - 1];
                    var b = corner.Curve[index];
                    var step = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    var chord = Math.Atan2(b.Y - a.Y, b.X - a.X);
                    Assert.LessOrEqual(Math.Abs(Angle(corner.Headings[index] - corner.Headings[index - 1])), step / smallest * 1.001 + 1e-9, "no kink in the corner");
                    Assert.LessOrEqual(Math.Abs(Angle(chord - corner.Headings[index - 1])), step / smallest + 1e-6, "the curve follows its headings");
                }
            }
        }

        private static double Angle(double value)
        {
            while (value > Math.PI)
                value -= 2.0 * Math.PI;
            while (value < -Math.PI)
                value += 2.0 * Math.PI;
            return value;
        }

        /// <summary>The port section and the arm's layers at the port lie exactly in the side spline's cross-section.</summary>
        private static void AssertArmEndsInSideProfile(OmsiRoadPieceLayout layout, OmsiCrossSectionLayers side, OmsiSplineRecord sideSpline)
        {
            var arm = layout.Arm;
            var frame = layout.Frame;
            var start = new OmsiSplineRecord
            {
                LocalX = arm.PortTileX, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI, LengthMeters = 50,
                Height = sideSpline?.Height ?? arm.PortHeight, EndHeight = sideSpline?.EndHeight ?? arm.PortHeight,
                GradientStartPercent = sideSpline?.GradientStartPercent ?? arm.PortGradientPercent, GradientEndPercent = sideSpline?.GradientEndPercent ?? arm.PortGradientPercent,
                CantStartPercent = sideSpline?.CantStartPercent ?? arm.PortCantPercent, CantEndPercent = sideSpline?.CantEndPercent ?? arm.PortCantPercent
            };
            OmsiMapGeometry.GetLocalFrameAt(start, 0.0, out var centre, out var heading);
            var edges = side.Layers.SelectMany(layer => new[] { layer.Left, layer.Right }).Distinct().OrderBy(t => t).ToList();
            Assert.AreEqual(edges.Count, arm.PortSection.Count);
            for (var index = 0; index < edges.Count; index++)
            {
                var t = edges[index];
                var point = arm.PortSection[index];
                frame.ToTile(point.X, point.Y, out var tileX, out var tileY);
                Assert.AreEqual(centre.X + Math.Cos(heading) * t, tileX, 1e-6, "port section x at t " + t);
                Assert.AreEqual(centre.Y - Math.Sin(heading) * t, tileY, 1e-6, "port section y at t " + t);
                var profileHeight = side.Layers.Where(layer => t >= layer.Left - 1e-9 && t <= layer.Right + 1e-9).Max(layer => layer.Height);
                Assert.AreEqual(start.SurfaceHeightAt(0.0, t, OmsiSplineRecord.DefaultHalfCantWidth) + profileHeight, point.H + frame.OriginHeight, 1e-6,
                    "port section height at t " + t);
            }
            // The side road's layers along the arm end on the port's line at their own heights.
            foreach (var shape in layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.ArmLayer))
            {
                var layer = side.ByIndex(shape.LayerIndex);
                var atPort = shape.Points.Where(point => Math.Abs((point.X - arm.Port.X) * arm.DirectionX + (point.Y - arm.Port.Y) * arm.DirectionY) < 1e-6).ToList();
                Assert.AreEqual(shape.IsLine ? 1 : 2, atPort.Count, shape + " ends on the port's line");
                foreach (var point in atPort)
                {
                    frame.ToTile(point.X, point.Y, out var tileX, out var tileY);
                    var t = (tileX - centre.X) * Math.Cos(heading) - (tileY - centre.Y) * Math.Sin(heading);
                    Assert.IsTrue(Math.Abs(t - layer.Left) < 1e-6 || Math.Abs(t - layer.Right) < 1e-6, shape + " ends at its own edges");
                    Assert.AreEqual(start.SurfaceHeightAt(0.0, t, OmsiSplineRecord.DefaultHalfCantWidth) + layer.Height, point.H + frame.OriginHeight, 1e-6);
                }
            }
        }

        [Test]
        public void A1VergeAndHedgeEndAtTheCornersAndTheCyclePathCrossesTheMouth()
        {
            var layout = A1();
            AssertBuilt(layout);
            Assert.IsFalse(layout.Warnings.Any(warning => warning.Contains("cannot follow")), string.Join("\n", layout.Warnings));

            var verge = Main(layout, OmsiLayerKind.Verge).ToList();
            Assert.AreEqual(2, verge.Count);
            Assert.IsTrue(verge.All(shape => shape.Behaviour == OmsiLayerBehaviour.EndsAtCorner));
            Assert.AreEqual(1, verge.Count(shape => shape.Upstream == true && shape.Part == OmsiRoadPieceShapePart.BeforeMouth));
            Assert.AreEqual(1, verge.Count(shape => shape.Upstream == false && shape.Part == OmsiRoadPieceShapePart.AfterMouth));
            Assert.IsTrue(Main(layout, OmsiLayerKind.Hedge).All(shape => shape.Behaviour == OmsiLayerBehaviour.EndsAtCorner));
            Assert.AreEqual(2, Main(layout, OmsiLayerKind.Hedge).Count());

            var cycle = Main(layout, OmsiLayerKind.CyclePath).ToList();
            Assert.AreEqual(new[] { OmsiRoadPieceShapePart.BeforeMouth, OmsiRoadPieceShapePart.AcrossMouth, OmsiRoadPieceShapePart.AfterMouth },
                cycle.Select(shape => shape.Part).ToArray());
            var crossing = cycle[1];
            Assert.IsFalse(crossing.Raised, "the cycle path crosses at the carriageway's height");
            // The verge's upstream part ends on the corner's kerb line: its inner corner is where the corner leaves the main edge.
            var upCorner = layout.Corners.Single(corner => corner.Upstream);
            var edge = Layers(A1Main).Layers.Single(layer => layer.Kind == OmsiLayerKind.Carriageway).Right;
            Assert.IsTrue(verge[0].Points.Any(point => Math.Abs(point.S - upCorner.MainStation) < 1e-6 && Math.Abs(point.T - edge) < 1e-6));

            // The side road has no sidewalk: nothing turns round a corner, and the corners are flat.
            Assert.IsFalse(layout.Shapes.Any(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner));
            Assert.IsTrue(layout.Corners.All(corner => corner.Kind == OmsiRoadPieceCornerKind.Flat));
            Assert.AreEqual(120.0, layout.Corners.Single(corner => corner.Upstream).InteriorAngleDegrees, 1e-9);
            Assert.AreEqual(60.0, layout.Corners.Single(corner => !corner.Upstream).InteriorAngleDegrees, 1e-9);

            AssertArmEndsInSideProfile(layout, Layers(NarrowSide), null);
            AssertValidPolygons(layout);
            AssertSmoothCorners(layout);
        }

        [Test]
        public void A2AnAcuteWiderSideRoadGetsDifferentCornersAndItsSidewalksFollowThem()
        {
            var layout = A2(50);
            AssertBuilt(layout);
            var up = layout.Corners.Single(corner => corner.Upstream);
            var down = layout.Corners.Single(corner => !corner.Upstream);
            Assert.AreEqual(OmsiRoadPieceCornerKind.Kerb, up.Kind);
            Assert.AreEqual(OmsiRoadPieceCornerKind.Kerb, down.Kind);
            var mouthStation = layout.Frame.MouthStation;
            var upReach = mouthStation - up.MainStation;
            var downReach = down.MainStation - mouthStation;
            Assert.Greater(downReach, 2.0 * upReach, "the acute corner reaches much further along the main road");
            Assert.Greater(down.ArmDistance, up.ArmDistance);

            // Both sidewalks of the main road's right side turn round the corners and end exactly in the side road's sidewalks.
            var round = layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.Kind == OmsiLayerKind.Sidewalk).ToList();
            Assert.AreEqual(2, round.Count);
            var armSidewalks = layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.ArmLayer && shape.Kind == OmsiLayerKind.Sidewalk).ToList();
            Assert.AreEqual(2, armSidewalks.Count);
            foreach (var shape in round)
            {
                var meeting = shape.Points.Count(point => armSidewalks.Any(arm => arm.Points.Any(other =>
                    Math.Abs(other.X - point.X) < 1e-6 && Math.Abs(other.Y - point.Y) < 1e-6 && Math.Abs(other.H - point.H) < 1e-6)));
                Assert.AreEqual(2, meeting, shape + " ends on both edges of the side road's sidewalk");
            }
            Assert.IsTrue(layout.Shapes.Any(shape => shape.Kind == OmsiLayerKind.Kerb && shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.IsLine));

            AssertArmEndsInSideProfile(layout, Layers(WideSide), null);
            AssertValidPolygons(layout);
            AssertSmoothCorners(layout);
            Assert.AreEqual(Math.Sin(50 * Math.PI / 180), layout.Arm.DirectionX, 1e-12, "the side road keeps its angle without a kink");
        }

        [TestCase(25)]
        [TestCase(35)]
        [TestCase(40)]
        public void ACornerUnderFortyFiveDegreesBecomesATaperWithALongFlareAndAWarning(int angle)
        {
            var layout = A2(angle);
            AssertBuilt(layout);
            var down = layout.Corners.Single(corner => !corner.Upstream);
            Assert.AreEqual(OmsiRoadPieceCornerKind.Taper, down.Kind);
            // Three widths of the 7-m side carriageway would be 21 m; the auto flare stops at 15 m (owner, 19.12.2026).
            Assert.AreEqual(15.0, down.Flare, 1e-9, "flare of three widths of the side carriageway, at most 15 m");
            Assert.AreEqual(Math.Atan(0.5 * 7.0 / 15.0) * 180.0 / Math.PI, down.KinkDegrees, 1e-9, "kink atan(half the side carriageway / flare)");
            Assert.AreEqual(down.Radius, down.FlareRadius, "a taper has no basket arc");
            Assert.IsTrue(layout.Warnings.Any(warning => warning.Contains("acute at " + angle + "°") && warning.Contains("taper with a flare of 15 m")),
                string.Join("\n", layout.Warnings));
            Assert.IsFalse(layout.Shapes.Any(shape => shape.Kind == OmsiLayerKind.Kerb && shape.Upstream == false && shape.Part == OmsiRoadPieceShapePart.RoundCorner),
                "no kerb round a taper");
            AssertTaper(layout, down);
            var up = layout.Corners.Single(corner => corner.Upstream);
            Assert.AreEqual(OmsiRoadPieceCornerKind.Kerb, up.Kind, "the obtuse corner stays kerbed");
            AssertValidPolygons(layout);
        }

        /// <summary>
        /// The auto taper's flare is three widths of the side carriageway, at most 15 m (owner, 19.12.2026): narrow side roads keep three
        /// widths, an 11-m side road gets 15 m and with it a sharper kink of atan(5.5 / 15).
        /// </summary>
        [TestCase(4.0, 12.0)]
        [TestCase(5.0, 15.0)]
        [TestCase(7.0, 15.0)]
        [TestCase(11.0, 15.0)]
        public void TheAutoTaperFlareIsThreeSideWidthsAtMostFifteenMetres(double sideCarriageway, double expectedFlare)
        {
            Assert.AreEqual(expectedFlare, OmsiRoadPieceLayout.AutoTaperFlare(sideCarriageway), 1e-12);
            var side = Layers(SideStreet(sideCarriageway));
            var layout = OmsiRoadPieceLayout.Build(Piece(0, 300, 150, OmsiRoadPieceSide.Right, 35), Layers(Street), side, Spline(320));
            AssertBuilt(layout);
            var down = layout.Corners.Single(corner => !corner.Upstream);
            Assert.AreEqual(OmsiRoadPieceCornerKind.Taper, down.Kind);
            Assert.AreEqual(expectedFlare, down.Flare, 1e-9);
            Assert.AreEqual(Math.Atan(0.5 * sideCarriageway / expectedFlare) * 180.0 / Math.PI, down.KinkDegrees, 1e-9);
            AssertTaper(layout, down);
            AssertValidPolygons(layout);
        }

        /// <summary>A side street with 2-m sidewalks and a carriageway of this width: one lane up to 5 m, two up to 10 m, else four.</summary>
        private static string SideStreet(double carriageway)
        {
            var lanes = carriageway <= 4.0 ? 1 : carriageway <= 10.0 ? 2 : 4;
            var lane = (carriageway / lanes).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var drives = Enumerable.Range(0, lanes).Select(index => "drive " + lane + (index < lanes / 2 ? " back" : string.Empty));
            return "walk 2 | " + string.Join(" | ", drives) + " | walk 2";
        }

        /// <summary>A flare the user chose longer than the auto flare is kept, also beyond 15 m.</summary>
        [Test]
        public void AnAcuteCornerKeepsALongerFlareTheUserChose()
        {
            var definition = Piece(0, 300, 150, OmsiRoadPieceSide.Right, 35);
            definition.Mouths[0].Downstream.Flare = 25.0;
            var layout = OmsiRoadPieceLayout.Build(definition, Layers(Street), Layers(SideStreet(11.0)), Spline(320));
            AssertBuilt(layout);
            var down = layout.Corners.Single(corner => !corner.Upstream);
            Assert.AreEqual(OmsiRoadPieceCornerKind.Taper, down.Kind);
            Assert.AreEqual(25.0, down.Flare, 1e-9);
            Assert.AreEqual(Math.Atan(5.5 / 25.0) * 180.0 / Math.PI, down.KinkDegrees, 1e-9);
            AssertTaper(layout, down);
        }

        /// <summary>Wide sidewalks as on Grundorf's streets (3 m and 5 m), whose outlines crossed themselves round a taper before the mitre.</summary>
        internal const string WideWalkStreet = "walk 3 | drive 4 back | drive 4 | walk 3";

        internal const string WiderWalkStreet = "walk 4.9 | drive 4 back | drive 4 | walk 4.9";

        /// <summary>
        /// Round a taper (under 45°) the sidewalk's outer edge leaves the main road mitred where the parallel to the kinked kerb line meets
        /// it, mainDistance * tan(kink / 2) before the corner's start, and does not run back along s: behind that station the sidewalk is
        /// the plain band. Every line parallel to the kerb line across the sidewalk begins at that station, where the spline's band ends
        /// (ADR 106, acute angles on wide sidewalks).
        /// </summary>
        [TestCase(20.0, OmsiRoadPieceSide.Right)]
        [TestCase(25.0, OmsiRoadPieceSide.Right)]
        [TestCase(30.0, OmsiRoadPieceSide.Right)]
        [TestCase(35.0, OmsiRoadPieceSide.Right)]
        [TestCase(40.0, OmsiRoadPieceSide.Right)]
        [TestCase(44.0, OmsiRoadPieceSide.Right)]
        [TestCase(136.0, OmsiRoadPieceSide.Right)]
        [TestCase(140.0, OmsiRoadPieceSide.Right)]
        [TestCase(145.0, OmsiRoadPieceSide.Right)]
        [TestCase(150.0, OmsiRoadPieceSide.Right)]
        [TestCase(155.0, OmsiRoadPieceSide.Right)]
        [TestCase(160.0, OmsiRoadPieceSide.Right)]
        [TestCase(20.0, OmsiRoadPieceSide.Left)]
        [TestCase(25.0, OmsiRoadPieceSide.Left)]
        [TestCase(30.0, OmsiRoadPieceSide.Left)]
        [TestCase(35.0, OmsiRoadPieceSide.Left)]
        [TestCase(40.0, OmsiRoadPieceSide.Left)]
        [TestCase(44.0, OmsiRoadPieceSide.Left)]
        [TestCase(136.0, OmsiRoadPieceSide.Left)]
        [TestCase(140.0, OmsiRoadPieceSide.Left)]
        [TestCase(145.0, OmsiRoadPieceSide.Left)]
        [TestCase(150.0, OmsiRoadPieceSide.Left)]
        [TestCase(155.0, OmsiRoadPieceSide.Left)]
        [TestCase(160.0, OmsiRoadPieceSide.Left)]
        public void RoundATaperAWideSidewalksOuterEdgeLeavesTheMainRoadMitred(double angle, OmsiRoadPieceSide side)
        {
            foreach (var mainProfile in new[] { WideWalkStreet, WiderWalkStreet })
            {
                var main = Layers(mainProfile);
                var layout = OmsiRoadPieceLayout.Build(Piece(0, 300, 150, side, angle), main, Layers(WideWalkStreet), Spline(320));
                var what = mainProfile + ", " + side + ", " + angle + "°";
                Assert.IsTrue(layout.IsBuilt, what + ": " + string.Join(Environment.NewLine, layout.Errors));
                AssertValidPolygons(layout);
                var sidewalk = (side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide).Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
                var innerT = side == OmsiRoadPieceSide.Right ? sidewalk.Left : sidewalk.Right;
                var outerT = side == OmsiRoadPieceSide.Right ? sidewalk.Right : sidewalk.Left;
                var taper = layout.Corners.Single(corner => corner.Kind == OmsiRoadPieceCornerKind.Taper);
                Assert.AreEqual(angle < 90.0, !taper.Upstream, what);
                var round = layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.LayerIndex == sidewalk.Index &&
                                                          shape.Upstream == taper.Upstream);
                // Away from the mouth: towards the piece's start at the upstream corner, towards its end downstream.
                var away = taper.Upstream ? -1.0 : 1.0;
                var width = Math.Abs(outerT - taper.Curve[0].T);
                var expected = taper.MainStation + away * width * Math.Tan(taper.KinkDegrees * Math.PI / 180.0 / 2.0);
                var onOuterEdge = round.Points.Where(point => Math.Abs(point.T - outerT) < 1e-6).ToList();
                var cut = taper.Upstream ? onOuterEdge.Max(point => point.S) : onOuterEdge.Min(point => point.S);
                // Exact to a millimetre where both sidewalks are 3 m wide; from 4.9 m the line's distance already blends a little towards
                // the side road's 3 m at the mitre (about 3 mm further on).
                var tolerance = mainProfile == WideWalkStreet ? 1e-3 : 1e-2;
                Assert.AreEqual(expected, cut, tolerance, what + ": the outer edge leaves the main road at the mitre");
                foreach (var point in round.Points.Where(point => away * (point.S - cut) > 1e-6))
                    Assert.IsTrue(Math.Abs(point.T - innerT) < 1e-6 || Math.Abs(point.T - outerT) < 1e-6,
                        what + ": behind the mitre the sidewalk is the plain band, not " + point);
                foreach (var share in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
                {
                    var line = round.Parallel(innerT + (outerT - innerT) * share, 0.0, sidewalk.Height, sidewalk.Height);
                    Assert.AreEqual(cut, line.Points[0].S, 1e-6, what + ": the line at " + share + " of the sidewalk begins where its outer edge leaves the main road");
                    Assert.AreEqual(innerT + (outerT - innerT) * share, line.Points[0].T, 1e-6, what);
                }
            }
        }

        /// <summary>
        /// A street with sidewalks of <paramref name="width"/> metres, narrower than a road type allows (1 m): the .sli of 1-m sidewalks
        /// with their outer edges moved in (ADR 106, review H2: very narrow sidewalks round a taper).
        /// </summary>
        internal static byte[] NarrowWalkStreet(double width)
        {
            var text = OmsiRoadTypeWriter.Write(OmsiRoadType.Parse("walk 1 | drive 4 back | drive 4 | walk 1")).Sli;
            var outer = (4.0 + width).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
            Assert.IsTrue(text.Contains("\r\n5.000\r\n") && text.Contains("\r\n-5.000\r\n"), "the sidewalks' outer edges at 5 m");
            text = text.Replace("\r\n5.000\r\n", "\r\n" + outer + "\r\n").Replace("\r\n-5.000\r\n", "\r\n-" + outer + "\r\n");
            return OmsiTextFile.Encode(text, OmsiTextEncoding.Windows1252);
        }

        /// <summary>
        /// Both corners of the piece's mouth become tapers chosen by the user (kind=taper), their flare short enough for a kink of
        /// <paramref name="kinkDegrees"/> off the main road: atan(half the side carriageway's width / flare).
        /// </summary>
        internal static void ChooseTapers(OmsiRoadPieceDefinition definition, double kinkDegrees, double sideCarriageway = 8.0)
        {
            var flare = TaperWideningWidths() * sideCarriageway / Math.Tan(kinkDegrees * Math.PI / 180.0);
            foreach (var corner in new[] { definition.Mouths[0].Upstream, definition.Mouths[0].Downstream })
            {
                corner.Kind = OmsiRoadPieceCornerKind.Taper;
                corner.Flare = flare;
            }
        }

        private static double TaperWideningWidths() => OmsiRoadPieceLayout.TaperWideningWidths;

        /// <summary>
        /// At each taper of the layout every line parallel to the kerb line across the mouth side's sidewalk begins where its outer edge
        /// leaves the main road (<see cref="OuterEdgeCut"/>), at its own place across, and counts its shares from the corner's start. Each
        /// line ends at its place across the side road's partner layer, as the generator's lines do, so the outer edge is the layer's own.
        /// </summary>
        private static void AssertParallelsBeginAtTheMitre(OmsiRoadPieceLayout layout, OmsiCrossSectionLayers main, OmsiCrossSectionLayers sideLayers,
            OmsiRoadPieceSide side, string what)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var sidewalk = (side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide).Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var innerT = side == OmsiRoadPieceSide.Right ? sidewalk.Left : sidewalk.Right;
            var outerT = side == OmsiRoadPieceSide.Right ? sidewalk.Right : sidewalk.Left;
            var tapers = layout.Corners.Where(corner => corner.Kind == OmsiRoadPieceCornerKind.Taper).ToList();
            Assert.IsNotEmpty(tapers, what);
            foreach (var taper in tapers)
            {
                var round = layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.LayerIndex == sidewalk.Index &&
                                                          shape.Upstream == taper.Upstream);
                var cut = OuterEdgeCut(round, sidewalk, outerT);
                var away = taper.Upstream ? -1.0 : 1.0;
                Assert.Greater(away * (cut - taper.MainStation), 0.0, what + ": the outer edge leaves the main road before the corner's start");
                var partner = sideLayers.ByIndex(round.PartnerLayerIndex);
                var sideOuter = taper.Upstream == sigma > 0 ? partner.Right : partner.Left;
                var sideInner = taper.Upstream == sigma > 0 ? partner.Left : partner.Right;
                foreach (var share in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
                {
                    var line = round.Parallel(innerT + (outerT - innerT) * share, sideInner + (sideOuter - sideInner) * share, sidewalk.Height, partner.Height);
                    Assert.AreEqual(cut, line.Points[0].S, 1e-6, what + ": the line at " + share + " of the sidewalk begins where its outer edge leaves the main road");
                    Assert.AreEqual(innerT + (outerT - innerT) * share, line.Points[0].T, 1e-6, what);
                    Assert.IsNotNull(line.KerbStart, what + ": the line at " + share + " counts its shares from the corner's start");
                    Assert.AreEqual(taper.MainStation, line.KerbStart.Value, 1e-6, what);
                    Assert.Less(line.Shares[0], 0.0, what + ": the line begins before the corner's start");
                    Assert.Greater(line.Shares[1], line.Shares[0], what + ": the shares along the line at " + share + " grow");
                    for (var index = 2; index < line.Shares.Count; index++)
                        Assert.GreaterOrEqual(line.Shares[index], line.Shares[index - 1], what + ": the shares along the line at " + share + " grow");
                }
            }
        }

        /// <summary>
        /// Where the outer edge of a layer round a corner leaves the main road: the first point of its parallel, which the ring's outline
        /// holds as well (the extreme station of the ring's points on that edge is not it where the edge comes back to that t further on).
        /// </summary>
        private static double OuterEdgeCut(OmsiRoadPieceShape round, OmsiCrossSectionLayer layer, double outerT)
        {
            var first = round.Parallel(outerT, 0.0, layer.Height, layer.Height).Points[0];
            Assert.AreEqual(outerT, first.T, 1e-6);
            Assert.IsTrue(round.Points.Any(point => Math.Abs(point.S - first.S) < 1e-6 && Math.Abs(point.T - outerT) < 1e-6), round + ": the outline holds the outer edge's mitre");
            return first.S;
        }

        /// <summary>
        /// A taper chosen by the user at a corner of 60° or 120° with a short flare kinks 30° to 60° off the main road; the sidewalk's outer
        /// edge leaves the main road mitred W * tan(kink / 2) before the corner's start (up to 0.58 W) and every parallel begins there
        /// (ADR 106, review S2).
        /// </summary>
        [TestCase(60.0, OmsiRoadPieceSide.Right, 30.0)]
        [TestCase(60.0, OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(60.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(120.0, OmsiRoadPieceSide.Right, 45.0)]
        [TestCase(120.0, OmsiRoadPieceSide.Left, 30.0)]
        [TestCase(120.0, OmsiRoadPieceSide.Left, 60.0)]
        public void AChosenTaperWithAShortFlareLeavesTheMainRoadMitred(double angle, OmsiRoadPieceSide side, double kink)
        {
            var main = Layers(WideWalkStreet);
            var definition = Piece(0, 300, 150, side, angle);
            ChooseTapers(definition, kink);
            var layout = OmsiRoadPieceLayout.Build(definition, main, Layers(WideWalkStreet), Spline(320));
            var what = side + ", " + angle + "°, kink " + kink + "°";
            Assert.IsTrue(layout.IsBuilt, what + ": " + string.Join(Environment.NewLine, layout.Errors));
            AssertValidPolygons(layout);
            var sidewalk = (side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide).Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var outerT = side == OmsiRoadPieceSide.Right ? sidewalk.Right : sidewalk.Left;
            Assert.AreEqual(2, layout.Corners.Count(corner => corner.Kind == OmsiRoadPieceCornerKind.Taper), what);
            foreach (var taper in layout.Corners)
            {
                Assert.AreEqual(kink, taper.KinkDegrees, 1e-6, what);
                var round = layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.LayerIndex == sidewalk.Index &&
                                                          shape.Upstream == taper.Upstream);
                var away = taper.Upstream ? -1.0 : 1.0;
                var width = Math.Abs(outerT - taper.Curve[0].T);
                var cut = OuterEdgeCut(round, sidewalk, outerT);
                Assert.AreEqual(taper.MainStation + away * width * Math.Tan(kink * Math.PI / 180.0 / 2.0), cut, 1e-3, what + ": the outer edge leaves the main road at the mitre");
            }
            AssertParallelsBeginAtTheMitre(layout, main, Layers(WideWalkStreet), side, what);
        }

        /// <summary>
        /// Round a taper in a curve of 150 m, on its inner and its outer side, the outlines stay simple and every parallel begins where the
        /// sidewalk's outer edge leaves the main road (ADR 106, review H1).
        /// </summary>
        [TestCase(150.0, 35.0, OmsiRoadPieceSide.Right)]
        [TestCase(150.0, 40.0, OmsiRoadPieceSide.Left)]
        [TestCase(150.0, 140.0, OmsiRoadPieceSide.Right)]
        [TestCase(150.0, 145.0, OmsiRoadPieceSide.Left)]
        [TestCase(-150.0, 35.0, OmsiRoadPieceSide.Right)]
        [TestCase(-150.0, 40.0, OmsiRoadPieceSide.Left)]
        [TestCase(-150.0, 140.0, OmsiRoadPieceSide.Right)]
        [TestCase(-150.0, 145.0, OmsiRoadPieceSide.Left)]
        public void RoundATaperInACurveTheSidewalksParallelsBeginAtTheMitre(double radius, double angle, OmsiRoadPieceSide side)
        {
            foreach (var mainProfile in new[] { WideWalkStreet, WiderWalkStreet })
            {
                var main = Layers(mainProfile);
                var layout = OmsiRoadPieceLayout.Build(Piece(0, 300, 150, side, angle), main, Layers(WideWalkStreet), Spline(320, radius));
                var what = mainProfile + ", R " + radius + ", " + side + ", " + angle + "°";
                Assert.IsTrue(layout.IsBuilt, what + ": " + string.Join(Environment.NewLine, layout.Errors));
                AssertValidPolygons(layout);
                AssertParallelsBeginAtTheMitre(layout, main, Layers(WideWalkStreet), side, what);
            }
        }

        /// <summary>
        /// A very narrow sidewalk (0.5 m; narrower bands are no sidewalk but details) round a taper: its mitre is 4 cm long, with a taper
        /// chosen with a long flare (kink 1.9°) under a centimetre, so the generator's thinning drops the own mitre of the line at the
        /// sidewalk's inner edge right after the lead point. The outlines stay simple and every parallel begins at the mitre (ADR 106,
        /// review H2). <paramref name="kink"/> 0 leaves the corners to the layout (a taper only at the acute corner).
        /// </summary>
        [TestCase(30.0, OmsiRoadPieceSide.Right, 0.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 0.0)]
        [TestCase(60.0, OmsiRoadPieceSide.Right, 1.9)]
        [TestCase(120.0, OmsiRoadPieceSide.Left, 1.9)]
        public void RoundATaperAVeryNarrowSidewalksParallelsBeginAtTheMitre(double angle, OmsiRoadPieceSide side, double kink)
        {
            var main = OmsiCrossSectionLayers.Classify(NarrowWalkStreet(0.5), @"Splines\Test\Road.sli", false);
            var definition = NarrowWalkPiece(angle, side, kink);
            var layout = OmsiRoadPieceLayout.Build(definition, main, Layers(WideWalkStreet), Spline(definition.EndStation + 20.0));
            var what = side + ", " + angle + "°, kink " + kink + "°";
            Assert.IsTrue(layout.IsBuilt, what + ": " + string.Join(Environment.NewLine, layout.Errors));
            AssertValidPolygons(layout);
            AssertParallelsBeginAtTheMitre(layout, main, Layers(WideWalkStreet), side, what);
            if (kink <= 0.0)
                return;
            var sidewalk = (side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide).Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var innerT = side == OmsiRoadPieceSide.Right ? sidewalk.Left : sidewalk.Right;
            foreach (var round in layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.LayerIndex == sidewalk.Index))
            {
                var line = round.Parallel(innerT, 0.0, sidewalk.Height, sidewalk.Height).Points;
                var gap = Math.Sqrt((line[1].X - line[0].X) * (line[1].X - line[0].X) + (line[1].Y - line[0].Y) * (line[1].Y - line[0].Y));
                Assert.Less(gap, 0.01, what + ": the inner line's own mitre lies within the generator's merge distance of the lead point");
            }
        }

        /// <summary>The piece for the very narrow sidewalks: with a chosen taper's long flare (<paramref name="kink"/> above 0) a longer piece.</summary>
        internal static OmsiRoadPieceDefinition NarrowWalkPiece(double angle, OmsiRoadPieceSide side, double kink)
        {
            if (kink <= 0.0)
                return Piece(0, 300, 150, side, angle);
            var definition = Piece(0, 400, 200, side, angle);
            ChooseTapers(definition, kink);
            return definition;
        }

        [Test]
        public void ACornerOfFiftyDegreesStaysKerbed()
        {
            var layout = A2(50);
            AssertBuilt(layout);
            Assert.IsTrue(layout.Corners.All(corner => corner.Kind == OmsiRoadPieceCornerKind.Kerb && corner.KinkDegrees == 0.0));
            Assert.IsFalse(layout.Warnings.Any(warning => warning.Contains("taper")), string.Join("\n", layout.Warnings));
            AssertSmoothCorners(layout);
        }

        /// <summary>
        /// A taper kinks a little off the main edge, widens straight over its flare measured along the (straight) main road, then turns
        /// smoothly into the side carriageway's edge.
        /// </summary>
        private static void AssertTaper(OmsiRoadPieceLayout layout, OmsiRoadPieceCornerLayout corner)
        {
            var frame = layout.Frame;
            var first = corner.Curve[0];
            frame.ToLocal(first.S - 0.001, first.T, out var x0, out var y0);
            frame.ToLocal(first.S + 0.001, first.T, out var x1, out var y1);
            var along = Math.Atan2(y1 - y0, x1 - x0);
            var main = corner.Upstream ? along : along + Math.PI;
            var kink = Math.Abs(Angle(corner.Headings[0] - main)) * 180.0 / Math.PI;
            Assert.AreEqual(corner.KinkDegrees, kink, 1e-6);
            Assert.Greater(kink, 1.0, "the taper kinks off the main edge");
            // The auto flare of at most 15 m gives an 11-m side road atan(5.5 / 15) = 20.1°.
            Assert.Less(kink, 22.0, "the kink is small");
            var last = 0;
            while (last + 1 < corner.Curve.Count && Math.Abs(Angle(corner.Headings[last + 1] - corner.Headings[0])) < 1e-9)
                last++;
            var end = corner.Curve[last];
            var projected = (end.X - first.X) * Math.Cos(main) + (end.Y - first.Y) * Math.Sin(main);
            Assert.AreEqual(corner.Flare, projected, 1e-6, "the straight widening runs the flare along the main road");
            for (var index = last + 1; index < corner.Curve.Count; index++)
            {
                var a = corner.Curve[index - 1];
                var b = corner.Curve[index];
                var step = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                Assert.LessOrEqual(Math.Abs(Angle(corner.Headings[index] - corner.Headings[index - 1])), step / Math.Max(corner.Radius, 0.01) * 1.001 + 1e-9,
                    "no further kink after the widening");
            }
            var armHeading = Math.Atan2(layout.Arm.DirectionY, layout.Arm.DirectionX);
            Assert.AreEqual(0.0, Angle(corner.Headings[corner.Headings.Count - 1] - armHeading), 1e-9, "the taper ends along the arm");
            Assert.Greater(OmsiRoadPieceLayout.SignedArea(layout.MouthSurface.Points), 0.0);
        }

        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void A3TheEdgesOfACurvedSlopedCantedPieceMatchTheSplineAtBothEnds(OmsiRoadPieceSide side)
        {
            var layout = A3(side, out var spline, out var main);
            AssertBuilt(layout);
            var frame = layout.Frame;
            var length = frame.Length;
            var checkedPoints = 0;
            foreach (var shape in layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer))
            {
                var layer = main.ByIndex(shape.LayerIndex);
                foreach (var point in shape.Points.Where(point => Math.Abs(point.S) < 1e-9 || Math.Abs(point.S - length) < 1e-9))
                {
                    var distance = frame.StartDistance + point.S;
                    OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var centre, out var heading);
                    frame.ToTile(point.X, point.Y, out var tileX, out var tileY);
                    Assert.AreEqual(centre.X + Math.Cos(heading) * point.T, tileX, 1e-3, shape + " x at " + point);
                    Assert.AreEqual(centre.Y - Math.Sin(heading) * point.T, tileY, 1e-3, shape + " y at " + point);
                    Assert.AreEqual(spline.SurfaceHeightAt(distance, point.T, OmsiSplineRecord.DefaultHalfCantWidth) + layer.Height, point.H + frame.OriginHeight, 1e-3,
                        shape + " height at " + point);
                    checkedPoints++;
                }
            }
            Assert.GreaterOrEqual(checkedPoints, 2 * main.Layers.Count);
            // Both piece ends cover the whole cross-section.
            foreach (var end in new[] { 0.0, length })
            {
                var ts = layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer).SelectMany(shape => shape.Points)
                    .Where(point => Math.Abs(point.S - end) < 1e-9).Select(point => point.T).ToList();
                Assert.AreEqual(main.Layers.Min(layer => layer.Left), ts.Min(), 1e-9);
                Assert.AreEqual(main.Layers.Max(layer => layer.Right), ts.Max(), 1e-9);
            }
            // The sidewalk continues across raised, its kerb with it lowered; the corners start behind the sidewalk and are flat.
            var across = layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.IsLine);
            Assert.AreEqual(OmsiLayerKind.Sidewalk, across.Kind);
            Assert.IsTrue(across.Raised);
            var kerb = layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && shape.IsLine);
            Assert.AreEqual(OmsiLayerKind.Kerb, kerb.Kind);
            Assert.IsTrue(kerb.Lowered);
            Assert.IsTrue(layout.Corners.All(corner => corner.Kind == OmsiRoadPieceCornerKind.Flat));
            Assert.IsFalse(layout.Warnings.Any(warning => warning.Contains("no kerb")), "the kerb runs across, no kerb is lost: " + string.Join("\n", layout.Warnings));
            var mouthSide = side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide;
            var sidewalk = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var outerEdge = side == OmsiRoadPieceSide.Right ? sidewalk.Right : sidewalk.Left;
            Assert.AreEqual(outerEdge, frame.OriginT, 1e-9, "the mouth point lies on the sidewalk's outer edge");
            Assert.IsTrue(layout.Corners.All(corner => Math.Abs(corner.Curve[0].T - outerEdge) < 1e-6));
            // The mouth's surface meets the sidewalk's outer edge at the sidewalk's height, and does not overlap it.
            var onEdge = layout.MouthSurface.Points.Where(point => Math.Abs(point.T - outerEdge) < 1e-9).ToList();
            Assert.Greater(onEdge.Count, 2);
            foreach (var point in onEdge)
                Assert.AreEqual(spline.SurfaceHeightAt(frame.StartDistance + point.S, point.T, OmsiSplineRecord.DefaultHalfCantWidth) + sidewalk.Height,
                    point.H + frame.OriginHeight, 1e-6);
            Assert.IsTrue(layout.MouthSurface.Points.All(point => side == OmsiRoadPieceSide.Right ? point.T >= outerEdge - 1e-6 : point.T <= outerEdge + 1e-6));
            AssertArmEndsInSideProfile(layout, Layers(SharedSurface), null);
            AssertValidPolygons(layout);
            AssertSmoothCorners(layout);
        }

        [TestCase(20.0, OmsiRoadPieceSide.Right)]
        [TestCase(45.0, OmsiRoadPieceSide.Right)]
        [TestCase(90.0, OmsiRoadPieceSide.Right)]
        [TestCase(135.0, OmsiRoadPieceSide.Right)]
        [TestCase(20.0, OmsiRoadPieceSide.Left)]
        [TestCase(45.0, OmsiRoadPieceSide.Left)]
        [TestCase(90.0, OmsiRoadPieceSide.Left)]
        [TestCase(135.0, OmsiRoadPieceSide.Left)]
        [TestCase(160.0, OmsiRoadPieceSide.Left)]
        public void EveryAngleAndSideGivesSmoothCornersAndValidOutlines(double angle, OmsiRoadPieceSide side)
        {
            foreach (var radius in new[] { 0.0, 150.0, -150.0 })
            {
                var spline = Spline(260, radius, 2, -1, 2, 2);
                var layout = OmsiRoadPieceLayout.Build(Piece(0, 240, 120, side, angle), Layers(Street), Layers(WideSide), spline);
                var inside = radius != 0.0 && (radius > 0.0) == (side == OmsiRoadPieceSide.Right);
                if (inside && (angle < 30.0 || angle > 150.0))
                {
                    // On the inside of a 150 m curve the main edge turns more than 20° within the corner's reach and meets the side road again.
                    Assert.IsFalse(layout.IsBuilt);
                    Assert.IsTrue(layout.Errors.Any(error => error.Contains("turns towards the side road")), string.Join("\n", layout.Errors));
                    continue;
                }
                AssertBuilt(layout);
                AssertValidPolygons(layout);
                AssertSmoothCorners(layout);
                AssertArmEndsInSideProfile(layout, Layers(WideSide), null);
                foreach (var corner in layout.Corners)
                {
                    // The corner ends on the side carriageway's edge.
                    var last = corner.Curve[corner.Curve.Count - 1];
                    var across = (last.X - 0.0) * layout.Arm.DirectionY - (last.Y - 0.0) * layout.Arm.DirectionX;
                    Assert.AreEqual(3.5, Math.Abs(across), 1e-6, "angle " + angle + " radius " + radius);
                }
            }
        }

        [Test]
        public void ASidewalkWithoutPartnerInTheSideRoadEndsAtTheCornerWithAWarning()
        {
            var layout = OmsiRoadPieceLayout.Build(Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Layers(Street), Layers(NarrowSide), Spline(100));
            AssertBuilt(layout);
            Assert.AreEqual(2, layout.Warnings.Count(warning => warning.Contains("cannot follow") && warning.Contains("sidewalk")), string.Join("\n", layout.Warnings));
            var right = Layers(Street).RightSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var sidewalk = layout.Shapes.Where(shape => shape.LayerIndex == right.Index && shape.Role == OmsiRoadPieceShapeRole.MainLayer).ToList();
            Assert.AreEqual(2, sidewalk.Count);
            Assert.IsTrue(sidewalk.All(shape => shape.Behaviour == OmsiLayerBehaviour.EndsAtCorner));
            AssertValidPolygons(layout);
        }

        [Test]
        public void ASharedSurfaceSideRoadMakesFlatCorners()
        {
            var layout = OmsiRoadPieceLayout.Build(Piece(0, 80, 40, OmsiRoadPieceSide.Left, 100), Layers(Street), Layers(SharedSurface), Spline(100));
            AssertBuilt(layout);
            Assert.IsTrue(layout.Corners.All(corner => corner.Kind == OmsiRoadPieceCornerKind.Flat));
            Assert.AreEqual(2, layout.Warnings.Count(warning => warning.Contains("no kerb")));
        }

        [Test]
        public void AHeightDifferenceOfThreeMetresPreventsTheMouthAndLessRampsWithAWarning()
        {
            var main = Spline(100);
            var refused = OmsiRoadPieceLayout.Build(Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Layers(Street), Layers(WideSide), main,
                new OmsiSplineRecord { Height = 13.0, EndHeight = 13.0, LengthMeters = 40 });
            Assert.IsFalse(refused.IsBuilt);
            Assert.IsTrue(refused.Errors.Any(error => error.Contains("3 m above")), string.Join("\n", refused.Errors));

            var side = new OmsiSplineRecord { Height = 11.2, EndHeight = 12.0, GradientStartPercent = 2, GradientEndPercent = 2, CantStartPercent = 1, CantEndPercent = 1, LengthMeters = 40 };
            var ramp = OmsiRoadPieceLayout.Build(Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Layers(Street), Layers(WideSide), main, side);
            AssertBuilt(ramp);
            Assert.IsTrue(ramp.Warnings.Any(warning => warning.Contains("1.2 m above")), string.Join("\n", ramp.Warnings));
            Assert.AreEqual(1.2, ramp.Arm.HeightDifference, 1e-9);
            Assert.LessOrEqual(Math.Abs(ramp.Arm.RampGradientPercent), 10.0 + 1e-9, "the arm grows to keep the ramp at 1 in 10");
            Assert.AreEqual(11.2, ramp.Arm.PortHeight, 1e-9);
            AssertArmEndsInSideProfile(ramp, Layers(WideSide), side);
            AssertValidPolygons(ramp);

            var steep = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            steep.Mouths[0].ArmLength = 12;
            var steepArm = OmsiRoadPieceLayout.Build(steep, Layers(Street), Layers(WideSide), main, side);
            AssertBuilt(steepArm);
            Assert.IsTrue(steepArm.Warnings.Any(warning => warning.Contains("steeper than 1 in 10")), string.Join("\n", steepArm.Warnings));
            AssertArmEndsInSideProfile(steepArm, Layers(WideSide), side);
        }

        [Test]
        public void AShortFixedArmWarnsWhenItMustTurnTheMainRoadsCrossSlope()
        {
            // A level side road at the main road's height: no rise, but the main road's 8 % cant has to be turned into the side road's 0 %.
            var side = new OmsiSplineRecord { Height = 10.0, EndHeight = 10.0, LengthMeters = 40 };
            var automatic = OmsiRoadPieceLayout.Build(Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Layers(Street), Layers(WideSide), Spline(100, cantStart: 8, cantEnd: 8), side);
            AssertBuilt(automatic);
            Assert.IsFalse(automatic.Warnings.Any(warning => warning.Contains("steeper than 1 in 10")), string.Join("\n", automatic.Warnings));

            var definition = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            definition.Mouths[0].ArmLength = automatic.Arm.RampStart + 1.0;
            var canted = OmsiRoadPieceLayout.Build(definition, Layers(Street), Layers(WideSide), Spline(100, cantStart: 8, cantEnd: 8), side);
            AssertBuilt(canted);
            Assert.IsTrue(canted.Warnings.Any(warning => warning.Contains("steeper than 1 in 10")), string.Join("\n", canted.Warnings));

            var level = OmsiRoadPieceLayout.Build(definition, Layers(Street), Layers(WideSide), Spline(100), side);
            AssertBuilt(level);
            Assert.IsFalse(level.Warnings.Any(warning => warning.Contains("steeper than 1 in 10")), string.Join("\n", level.Warnings));
        }

        [Test]
        public void ACornerReachingOutsideThePieceOrAShortArmIsRefused()
        {
            var outside = OmsiRoadPieceLayout.Build(Piece(0, 60, 50, OmsiRoadPieceSide.Right, 40), Layers(Street), Layers(WideSide), Spline(100));
            Assert.IsFalse(outside.IsBuilt);
            Assert.IsTrue(outside.Errors.Any(error => error.Contains("downstream corner reaches") && error.Contains("past the piece's end")), string.Join("\n", outside.Errors));

            var definition = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            definition.Mouths[0].ArmLength = 3;
            var shortArm = OmsiRoadPieceLayout.Build(definition, Layers(Street), Layers(WideSide), Spline(100));
            Assert.IsFalse(shortArm.IsBuilt);
            Assert.IsTrue(shortArm.Errors.Any(error => error.Contains("shorter than its corners reach")), string.Join("\n", shortArm.Errors));
        }

        [Test]
        public void AFlareStartsTheCornerThatMuchEarlierWithoutAKink()
        {
            var definition = Piece(0, 120, 60, OmsiRoadPieceSide.Right, 90);
            var plain = OmsiRoadPieceLayout.Build(definition, Layers(Street), Layers(WideSide), Spline(150));
            definition.Mouths[0].Upstream.Flare = 6;
            var flared = OmsiRoadPieceLayout.Build(definition, Layers(Street), Layers(WideSide), Spline(150));
            AssertBuilt(flared);
            var before = plain.Corners.Single(corner => corner.Upstream).MainStation;
            var after = flared.Corners.Single(corner => corner.Upstream);
            Assert.AreEqual(before - 6.0, after.MainStation, 1e-3);
            Assert.Greater(after.FlareRadius, after.Radius);
            AssertSmoothCorners(flared);
            AssertValidPolygons(flared);
        }

        [Test]
        public void ASetbackShiftsTheCrossingLayerOutwardsInAnS()
        {
            var main = Layers(A1Main);
            var definition = Piece(0, 100, 50, OmsiRoadPieceSide.Right, 90);
            var cycle = main.RightSide.Single(layer => layer.Kind == OmsiLayerKind.CyclePath);
            definition.Mouths[0].UpstreamLayers.Set(cycle, OmsiLayerBehaviour.ContinuesAcross, 2.0);
            definition.Mouths[0].DownstreamLayers.Set(cycle, OmsiLayerBehaviour.ContinuesAcross, 2.0);
            var layout = OmsiRoadPieceLayout.Build(definition, main, Layers(NarrowSide), Spline(120));
            AssertBuilt(layout);
            var across = Main(layout, OmsiLayerKind.CyclePath).Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth);
            Assert.AreEqual(cycle.Left + 2.0, across.Points.Min(point => point.T), 1e-6);
            var before = Main(layout, OmsiLayerKind.CyclePath).Single(shape => shape.Part == OmsiRoadPieceShapePart.BeforeMouth);
            Assert.AreEqual(cycle.Left, before.Points.Where(point => point.S < 1e-9).Min(point => point.T), 1e-9, "unshifted at the piece's end");
            Assert.IsTrue(layout.Warnings.Any(warning => warning.Contains("overlaps layer 5 (hedge)")), string.Join("\n", layout.Warnings));
            AssertValidPolygons(layout);
        }
    }
}
