using System;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The terrain fitted to a road stays below its surface everywhere (ADR 107): openOMSI fits the ground to aligned roads instead of cutting
    /// it away, and without alignment draws the raw grid, so no grid triangle may reach through the carriageway, whichever diagonal splits it.
    /// </summary>
    public sealed class OmsiTerrainClearanceTests
    {
        /// <summary>Raised kerbs: 2 m pavements 0.15 m high beside an 8 m carriageway at the spline's height.</summary>
        private const string HighKerb =
            "[profile]\r\n0\r\n[profilepnt]\r\n-6\r\n0.15\r\n0\r\n1\r\n[profilepnt]\r\n-4\r\n0.15\r\n0.1\r\n1\r\n[profilepnt]\r\n-4\r\n0\r\n0.12\r\n1\r\n" +
            "[profilepnt]\r\n4\r\n0\r\n0.88\r\n1\r\n[profilepnt]\r\n4\r\n0.15\r\n0.9\r\n1\r\n[profilepnt]\r\n6\r\n0.15\r\n1\r\n1\r\n" +
            "[heightprofile]\r\n-6\r\n0\r\n0\r\n0\r\n\r\n[heightprofile]\r\n0\r\n6\r\n0\r\n0\r\n";

        private const double Clearance = 0.15;

        /// <summary>The grid height at a world position, the higher of the two ways a cell can be split into triangles.</summary>
        internal static double GridHeight(float[] heights, double x, double y, double step)
        {
            var across = x / step;
            var up = y / step;
            var column = Math.Max(0, Math.Min(OmsiTerrain.Resolution - 2, (int)Math.Floor(across)));
            var row = Math.Max(0, Math.Min(OmsiTerrain.Resolution - 2, (int)Math.Floor(up)));
            var u = across - column;
            var v = up - row;
            double h00 = heights[row * OmsiTerrain.Resolution + column], h10 = heights[row * OmsiTerrain.Resolution + column + 1];
            double h01 = heights[(row + 1) * OmsiTerrain.Resolution + column], h11 = heights[(row + 1) * OmsiTerrain.Resolution + column + 1];
            var rising = u >= v ? h00 + u * (h10 - h00) + v * (h11 - h10) : h00 + v * (h01 - h00) + u * (h11 - h01);
            var falling = u + v <= 1.0 ? h00 + u * (h10 - h00) + v * (h01 - h00) : h11 + (1.0 - u) * (h01 - h11) + (1.0 - v) * (h10 - h11);
            return Math.Max(rising, falling);
        }

        private static OmsiSplineRecord Road(double cant)
        {
            // 100 m long, 30 degrees off the grid, rising 3 %.
            var spline = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 120, StartY = 80, StartHeight = 2, EndX = 120 + 100 * Math.Sin(Math.PI / 6), EndY = 80 + 100 * Math.Cos(Math.PI / 6), EndHeight = 5,
                HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 200
            }, null).Pieces[0].AsRecord();
            spline.CantStartPercent = cant;
            spline.CantEndPercent = cant;
            return spline;
        }

        [TestCase(0.0, 0.0)]
        [TestCase(0.0, 3.0)]
        [TestCase(6.0, 3.0)]
        [TestCase(-4.0, -2.0)]
        public void NoGridTriangleRisesThroughARaisedKerbRoadAtAnAngleToTheGrid(double cant, double groundAboveRoad)
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(HighKerb), @"Splines\road.sli");
            var spline = Road(cant);
            var road = new OmsiShapedRoad(new OmsiTileSummary(), spline, profile, 300);
            // The ground follows the road's own height plus an offset: a cutting above, an embankment below.
            var heights = new float[OmsiTerrain.Resolution * OmsiTerrain.Resolution];
            for (var row = 0; row < OmsiTerrain.Resolution; row++)
                for (var column = 0; column < OmsiTerrain.Resolution; column++)
                    heights[row * OmsiTerrain.Resolution + column] = (float)(2.0 + 0.03 * Math.Max(0.0, row * 5.0 - 80.0) + groundAboveRoad);
            OmsiTerrainShaping.Shape(heights, 0, 0, 300, new[] { road }, new OmsiTerrainShapeSettings());

            var worst = double.MinValue;
            for (var along = 0.0; along <= spline.LengthMeters; along += 0.37)
            {
                OmsiMapGeometry.GetLocalFrameAt(spline, along, out var position, out var heading);
                for (var lateral = -6.0; lateral <= 6.0; lateral += 0.1)
                {
                    var x = position.X + Math.Cos(heading) * lateral;
                    var y = position.Y - Math.Sin(heading) * lateral;
                    // The lowest part of the cross-section there: the carriageway up to the kerb's face, the pavement beyond.
                    var surface = spline.SurfaceHeightAt(along, lateral, 6.0) + (Math.Abs(lateral) <= 4.0 ? 0.0 : 0.15);
                    worst = Math.Max(worst, GridHeight(heights, x, y, 5.0) - (surface - Clearance));
                }
            }
            Assert.LessOrEqual(worst, 0.005, "The grid rises above the road surface less its clearance by " + worst + " m.");
        }

        [Test]
        public void UnderTheCarriagewayTheGroundLiesBelowItsLowestPartNotTheKerbs()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(HighKerb), @"Splines\road.sli");
            var road = new OmsiShapedRoad(new OmsiTileSummary(), OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 150, EndY = 200, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual,
                MaximumPieceLength = 200
            }, null).Pieces[0].AsRecord(), profile, 300);
            Assert.AreEqual(0.15, road.EdgeHeight, 1e-9);
            Assert.AreEqual(0.0, road.LowestHeight, 1e-9);
            var heights = Enumerable.Repeat(2f, OmsiTerrain.Resolution * OmsiTerrain.Resolution).ToArray();
            OmsiTerrainShaping.Shape(heights, 0, 0, 300, new[] { road }, new OmsiTerrainShapeSettings());
            // Under the middle 15 cm below the carriageway, no longer 10 cm above it as 5 cm below the kerb was.
            Assert.AreEqual(1.85, heights[30 * OmsiTerrain.Resolution + 30], 1e-5);
            // 5 m out, under the pavement, the cell reaches under the carriageway; 10 m out, 4 m beyond the pavement, the cell reaches under the
            // pavement, so the ground lies 15 cm below it rather than 5 cm below the kerb.
            Assert.AreEqual(1.85, heights[30 * OmsiTerrain.Resolution + 31], 1e-5);
            Assert.AreEqual(2.00, heights[30 * OmsiTerrain.Resolution + 32], 1e-5);
        }

        private sealed class Hill : IOmsiTerrainHeights
        {
            public bool TryGetHeight(double x, double y, out double height)
            {
                // Level at 2 m, with a bank 0.4 m higher east of x 152.
                height = x > 152.0 ? 2.4 : 2.0;
                return true;
            }
        }

        [Test]
        public void WithoutTerrainFittingThePlanWarnsWhereTheGroundLiesOverTheRoad()
        {
            OmsiRoadRequest Request(bool report) => new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 150, EndY = 150, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual,
                HalfWidthMeters = 4.0, ReportTerrainOverRoad = report
            };
            var warned = OmsiRoadPlanner.Plan(Request(true), new Hill());
            var warning = warned.Issues.Single(issue => issue.Message.StartsWith("Without terrain fitting", StringComparison.Ordinal));
            Assert.AreEqual(OmsiRoadIssueSeverity.Warning, warning.Severity);
            Assert.AreEqual(154.0, warning.WorldX, 1e-6);
            Assert.IsFalse(OmsiRoadPlanner.Plan(Request(false), new Hill()).Issues.Exists(issue => issue.Message.StartsWith("Without terrain fitting", StringComparison.Ordinal)));
        }

        private sealed class Level : IOmsiTerrainHeights
        {
            private readonly double height;

            public Level(double height)
            {
                this.height = height;
            }

            public bool TryGetHeight(double x, double y, out double value)
            {
                value = height;
                return true;
            }
        }

        [Test]
        public void TheWarningComparesTheGroundWithTheLowestPartOfTheCrossSectionAndItsCant()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(HighKerb), @"Splines\road.sli");
            // A level road at 2 m heading north; the cant of 4 % lowers the right (east) side by 0.24 m at the edge, 6 m out, and lifts the left.
            var spline = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 150, EndY = 150, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 200
            }, null).Pieces[0].AsRecord();
            spline.CantStartPercent = 4.0;
            spline.CantEndPercent = 4.0;
            var road = new OmsiShapedRoad(new OmsiTileSummary(), spline, profile, 300);
            // Ground at 1.9 m: below the centre's 2 m, but over the carriageway's outer (low) edge, 4 m east at 2 - 0.16 = 1.84 m.
            var over = OmsiRoadPlanner.GroundOverSurface(road, new Level(1.9), out var x, out _);
            Assert.AreEqual(1.9 - 1.84, over, 1e-6);
            Assert.AreEqual(154.0, x, 1e-6, "The lowest place is the carriageway's outer edge at the kerb's face, not the pavement beyond it.");
            // The inner (high) edge lies at 2.16 m: ground at 2.1 m lies over the centre and the outer side, never over the inner one.
            road.SampleSurface((px, py, surface) =>
            {
                if (px < 150.0 - 1e-6)
                    Assert.Greater(surface, 2.0, "West of the centre the cant lifts the surface.");
            });

            // The plan, whose pieces have no cant, checks with the profile across its whole width, and without one along the centre line.
            OmsiRoadRequest Request(OmsiSplineProfile withProfile) => new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 150, EndY = 150, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual,
                HalfWidthMeters = 6.0, ReportTerrainOverRoad = true, Profile = withProfile
            };
            bool Warns(OmsiRoadPlan plan) => plan.Issues.Exists(issue => issue.Message.StartsWith("Without terrain fitting", StringComparison.Ordinal));
            // Raised kerbs: the ground at 2.1 m lies under the kerbs at 2.15 m but 10 cm over the carriageway at 2 m.
            Assert.IsTrue(Warns(OmsiRoadPlanner.Plan(Request(profile), new Level(2.1))));
            Assert.IsTrue(Warns(OmsiRoadPlanner.Plan(Request(null), new Level(2.1))));
            Assert.IsFalse(Warns(OmsiRoadPlanner.Plan(Request(profile), new Level(2.04))));
            // Without a half width the centre is checked once.
            var centreOnly = Request(null);
            centreOnly.HalfWidthMeters = null;
            Assert.IsTrue(Warns(OmsiRoadPlanner.Plan(centreOnly, new Level(2.1))));
            Assert.IsFalse(Warns(OmsiRoadPlanner.Plan(centreOnly, new Level(2.04))));
        }

        [Test]
        public void AFreeStartAndAJoinedEndAreCheckedOnTheRoadAsItRuns()
        {
            // Planned from the joined end backwards and turned round: the warning still comes, where the bank lies.
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 150, EndY = 150, EndHeight = 2, EndJoinHeadingDegrees = 0.0,
                HeightMode = OmsiRoadHeightMode.Manual, HalfWidthMeters = 4.0, ReportTerrainOverRoad = true
            }, new Hill());
            var warning = plan.Issues.Single(issue => issue.Message.StartsWith("Without terrain fitting", StringComparison.Ordinal));
            Assert.AreEqual(154.0, warning.WorldX, 1e-6);
        }

        [TestCase(300.0, 12.0, 0.0)]
        [TestCase(300.0, 12.0, 6.0)]
        [TestCase(371.9, 12.0, 6.0)]
        [TestCase(300.0, 60.0, 0.0)]
        [TestCase(371.9, 60.0, 6.0)]
        public void InACuttingNoStepBesideASteepRoadIsSteeperThanTheSlope(double tileSize, double gradient, double cant)
        {
            // A road falling northwards through a hill 4 m above it; the caps lower grid corners up to a cell beside it, by the fall the cell
            // spans. At 60 %, as on the ramp to a lifted junction, that is more than the slope of 1:1.5 allows over one cell.
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(HighKerb), @"Splines\road.sli");
            var step = tileSize / (OmsiTerrain.Resolution - 1);
            var middle = step * 30.0;
            var spline = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = middle, StartY = 40, StartHeight = 30, EndX = middle, EndY = 240, EndHeight = 30 - gradient / 100.0 * 200, HeightMode = OmsiRoadHeightMode.Manual,
                MaximumPieceLength = 300
            }, null).Pieces[0].AsRecord();
            spline.CantStartPercent = cant;
            spline.CantEndPercent = cant;
            var road = new OmsiShapedRoad(new OmsiTileSummary(), spline, profile, tileSize);
            var heights = new float[OmsiTerrain.Resolution * OmsiTerrain.Resolution];
            for (var row = 0; row < OmsiTerrain.Resolution; row++)
                for (var column = 0; column < OmsiTerrain.Resolution; column++)
                {
                    var along = Math.Max(0.0, Math.Min(200.0, row * step - 40.0));
                    heights[row * OmsiTerrain.Resolution + column] = (float)(30.0 - gradient / 100.0 * along + 4.0);
                }
            var before = (float[])heights.Clone();
            var settings = new OmsiTerrainShapeSettings();
            OmsiTerrainShaping.Shape(heights, 0, 0, tileSize, new[] { road }, settings);

            // Between neighbouring grid points beside the road, across it, the ground rises no steeper than the slope of 1:1.5; and nothing rose.
            var steepest = 0.0;
            for (var row = (int)Math.Ceiling(60.0 / step); row * step <= 220.0; row++)
                for (var column = 0; column + 1 < OmsiTerrain.Resolution; column++)
                {
                    var at = row * OmsiTerrain.Resolution + column;
                    Assert.LessOrEqual(heights[at], before[at] + 1e-4);
                    var x = column * step;
                    // Only pairs with at least one point outside the road's 12 m and its cells.
                    var roadX = middle;
                    if (Math.Abs(x - roadX) < 6.0 + step && Math.Abs(x + step - roadX) < 6.0 + step)
                        continue;
                    steepest = Math.Max(steepest, Math.Abs(heights[at + 1] - heights[at]) / step);
                }
            Assert.LessOrEqual(steepest, 1.0 / settings.SlopeRatio + 1e-3);
            // The road still clears the grid everywhere.
            var worst = double.MinValue;
            road.SampleSurface((px, py, surface) => worst = Math.Max(worst, GridHeight(heights, px, py, step) - (surface - Clearance)));
            Assert.LessOrEqual(worst, 0.005);
        }

        [Test]
        public void TheSurfaceOfAnObjectGivesTheHeightOfItsNearestRim()
        {
            // A 10 m square sloping from 0 at its south edge to -1 at its north edge.
            var surface = new OmsiObjectSurface(new double[] { 0, 0, 0, 10, 0, 0, 10, 10, -1, 0, 0, 0, 10, 10, -1, 0, 10, -1 });
            Assert.AreEqual(-0.5, surface.NearestHeight(5, 5, out var inside).Value, 1e-9);
            Assert.AreEqual(0.0, inside, 1e-9);
            Assert.AreEqual(-1.0, surface.NearestHeight(5, 13, out var north).Value, 1e-9);
            Assert.AreEqual(3.0, north, 1e-9);
            Assert.AreEqual(-0.3, surface.NearestHeight(-2, 3, out var west).Value, 1e-9);
            Assert.AreEqual(2.0, west, 1e-9);
        }
    }
}
