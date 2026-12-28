using System;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The surface height of a spline along and across it, as openOMSI draws it (SplineCurve::height_at and offset_point in
    /// crates/omsi-geometry): gradient, [spline_h] cubic and cant, used by the spline surfaces the editor draws.
    /// </summary>
    public sealed class OmsiSplineSurfaceHeightTests
    {
        /// <summary>One 8 m wide strip from -4 to 4 at the road's height, tilting with the cant within 3 m of the centre.</summary>
        private const string Road = "[texture]\r\nroad.bmp\r\n\r\n[profile]\r\n0\r\n\r\n" +
                                    "[profilepnt]\r\n-4\r\n0\r\n0\r\n0.1\r\n\r\n" +
                                    "[profilepnt]\r\n4\r\n0\r\n1\r\n0.1\r\n\r\n" +
                                    "[halfcantwidth]\r\n3\r\n";

        private static OmsiSplineProfile Profile() => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Road), @"Splines\Test\road.sli");

        private static OmsiSurfaceMesh Mesh(OmsiSplineRecord spline) => OmsiSplineSurface.Build(spline, Profile()).Single();

        private static double VertexHeight(OmsiSurfaceMesh mesh, int vertex) => mesh.Positions[vertex * 3 + 1];

        /// <summary>openOMSI's height of a plain spline, written out independently: the gradient changes evenly along it.</summary>
        private static double OpenOmsiPlain(double start, double gradientStart, double gradientEnd, double length, double distance)
        {
            var share = Math.Max(0.0, Math.Min(1.0, distance / length));
            return start + distance * (gradientStart + (gradientEnd - gradientStart) * share * 0.5) / 100.0;
        }

        /// <summary>openOMSI's height of a [spline_h]: the Hermite cubic between both ends with their gradients.</summary>
        private static double OpenOmsiCubic(double start, double end, double gradientStart, double gradientEnd, double length, double distance)
        {
            var t = Math.Max(0.0, Math.Min(1.0, distance / length));
            double m0 = gradientStart / 100.0 * length, m1 = gradientEnd / 100.0 * length;
            return start + (t * t * t - 2 * t * t + t) * m0 + (3 * t * t - 2 * t * t * t) * (end - start) + (t * t * t - t * t) * m1;
        }

        [Test]
        public void AFlatSplineStaysFlatWithOneStep()
        {
            var spline = new OmsiSplineRecord { LocalX = 50, LocalY = 50, Height = 5, EndHeight = 5, LengthMeters = 40 };
            var mesh = Mesh(spline);
            Assert.AreEqual(4, mesh.VertexCount);
            for (var vertex = 0; vertex < mesh.VertexCount; vertex++)
                Assert.AreEqual(5.0, VertexHeight(mesh, vertex), 1e-12);
        }

        [Test]
        public void AConstantGradientRisesEvenlyWithOneStep()
        {
            var spline = new OmsiSplineRecord
            {
                LocalX = 50, LocalY = 50, Height = 5, EndHeight = 7, GradientStartPercent = 5, GradientEndPercent = 5, LengthMeters = 40
            };
            var mesh = Mesh(spline);
            Assert.AreEqual(4, mesh.VertexCount);
            Assert.AreEqual(5.0, VertexHeight(mesh, 0), 1e-12);
            Assert.AreEqual(7.0, VertexHeight(mesh, 2), 1e-12);
            Assert.AreEqual(7.0, VertexHeight(mesh, 3), 1e-12);
            Assert.AreEqual(6.0, spline.HeightAt(20), 1e-12);
        }

        [Test]
        public void AChangingGradientFollowsOpenOmsisCurveAtEveryStation()
        {
            var spline = new OmsiSplineRecord
            {
                LocalX = 50, LocalY = 50, Height = 5, EndHeight = 8, GradientStartPercent = 0, GradientEndPercent = 6, LengthMeters = 100
            };
            var mesh = Mesh(spline);
            // One station at least every 10 m where the height bends.
            var steps = mesh.VertexCount / 2 - 1;
            Assert.GreaterOrEqual(steps, 10);
            for (var step = 0; step <= steps; step++)
            {
                var distance = 100.0 * step / steps;
                var expected = OpenOmsiPlain(5, 0, 6, 100, distance);
                Assert.AreEqual(expected, VertexHeight(mesh, step * 2), 1e-9, "station " + distance);
                Assert.AreEqual(expected, VertexHeight(mesh, step * 2 + 1), 1e-9, "station " + distance);
            }
            Assert.AreEqual(5.75, spline.HeightAt(50), 1e-12);
            Assert.AreEqual(3.0, spline.GradientAtPercent(50), 1e-12);
        }

        [Test]
        public void ASplineHFollowsOpenOmsisCubicAndReachesItsEndHeight()
        {
            var spline = new OmsiSplineRecord
            {
                LocalX = 50, LocalY = 50, Height = 5, EndHeight = 9, GradientStartPercent = 2, GradientEndPercent = -2, LengthMeters = 80,
                IsSplineH = true
            };
            var mesh = Mesh(spline);
            var steps = mesh.VertexCount / 2 - 1;
            Assert.GreaterOrEqual(steps, 8);
            for (var step = 0; step <= steps; step++)
            {
                var distance = 80.0 * step / steps;
                Assert.AreEqual(OpenOmsiCubic(5, 9, 2, -2, 80, distance), VertexHeight(mesh, step * 2), 1e-9, "station " + distance);
            }
            Assert.AreEqual(9.0, VertexHeight(mesh, steps * 2), 1e-9);
            Assert.AreEqual(2.0, spline.GradientAtPercent(0), 1e-9);
            Assert.AreEqual(-2.0, spline.GradientAtPercent(80), 1e-9);
        }

        [Test]
        public void CantLowersTheRightSideWithinTheHalfCantWidth()
        {
            // Heading 0 runs north, so the right-hand side is east; 5 % cant over at most 3 m lowers it 15 cm.
            var spline = new OmsiSplineRecord
            {
                LocalX = 50, LocalY = 50, Height = 5, EndHeight = 5, LengthMeters = 40, CantStartPercent = 5, CantEndPercent = 5
            };
            var mesh = Mesh(spline);
            Assert.AreEqual(4, mesh.VertexCount);
            Assert.AreEqual(46.0, mesh.Positions[0], 1e-9);
            Assert.AreEqual(5.15, VertexHeight(mesh, 0), 1e-9);
            Assert.AreEqual(54.0, mesh.Positions[3], 1e-9);
            Assert.AreEqual(4.85, VertexHeight(mesh, 1), 1e-9);
            Assert.AreEqual(4.9, spline.SurfaceHeightAt(10, 2, 3), 1e-12);
            Assert.AreEqual(5.1, spline.SurfaceHeightAt(10, -2, 3), 1e-12);

            // A mirrored spline turns its cross-section over, but the cant still lowers the east side.
            spline.IsMirrored = true;
            var mirrored = Mesh(spline);
            Assert.AreEqual(54.0, mirrored.Positions[0], 1e-9);
            Assert.AreEqual(4.85, VertexHeight(mirrored, 0), 1e-9);

            // Negative cant lowers the left side instead.
            spline.IsMirrored = false;
            spline.CantStartPercent = spline.CantEndPercent = -5;
            Assert.AreEqual(4.85, VertexHeight(Mesh(spline), 0), 1e-9);
        }

        [Test]
        public void AChangingCantTwistsTheSurfaceInStepsOfTenMetres()
        {
            var spline = new OmsiSplineRecord
            {
                LocalX = 50, LocalY = 50, Height = 5, EndHeight = 5, LengthMeters = 40, CantStartPercent = 0, CantEndPercent = 4
            };
            var mesh = Mesh(spline);
            Assert.AreEqual(10, mesh.VertexCount);
            // At 20 m the cant is 2 %: the right edge (clamped to 3 m) is 6 cm lower.
            Assert.AreEqual(4.94, VertexHeight(mesh, 2 * 2 + 1), 1e-9);
            Assert.AreEqual(5.06, VertexHeight(mesh, 2 * 2), 1e-9);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SplitHalvesGiveTheSameSurfaceAsTheWholeSpline(bool splineH)
        {
            var whole = new OmsiSplineRecord
            {
                Height = 3, EndHeight = splineH ? 6.5 : 3 + 80 * (1 + 5) / 200.0, GradientStartPercent = 1, GradientEndPercent = 5, LengthMeters = 80,
                CantStartPercent = -2, CantEndPercent = 4, IsSplineH = splineH
            };
            const double cut = 30.0;
            // The halves as OmsiMapSession.SplitSpline writes them.
            var first = new OmsiSplineRecord
            {
                Height = whole.Height, EndHeight = whole.HeightAt(cut), GradientStartPercent = whole.GradientAtPercent(0),
                GradientEndPercent = whole.GradientAtPercent(cut), LengthMeters = cut, CantStartPercent = whole.CantStartPercent,
                CantEndPercent = whole.CantAtPercent(cut), IsSplineH = splineH
            };
            var second = new OmsiSplineRecord
            {
                Height = whole.HeightAt(cut), EndHeight = whole.HeightAt(80), GradientStartPercent = whole.GradientAtPercent(cut),
                GradientEndPercent = whole.GradientAtPercent(80), LengthMeters = 80 - cut, CantStartPercent = whole.CantAtPercent(cut),
                CantEndPercent = whole.CantEndPercent, IsSplineH = splineH
            };
            foreach (var across in new[] { -4.0, -1.5, 0.0, 2.0, 5.0 })
            {
                Assert.AreEqual(first.SurfaceHeightAt(cut, across, 3), second.SurfaceHeightAt(0, across, 3), 1e-9, "cut, across " + across);
                foreach (var distance in new[] { 0.0, 12.0, 29.0, 30.0, 47.0, 80.0 })
                {
                    var part = distance <= cut ? first.SurfaceHeightAt(distance, across, 3) : second.SurfaceHeightAt(distance - cut, across, 3);
                    Assert.AreEqual(whole.SurfaceHeightAt(distance, across, 3), part, 1e-9, "distance " + distance + ", across " + across);
                }
            }
        }
        /// <summary>A [spline_h] rising 4 m over 80 m with gradients that integrate to nothing: its heights come from the cubic, not the gradients.</summary>
        private static OmsiSplineRecord SplineH() => new OmsiSplineRecord
        {
            Id = 7, LocalX = 50, LocalY = 50, Height = 5, EndHeight = 9, GradientStartPercent = 2, GradientEndPercent = -2, LengthMeters = 80,
            IsSplineH = true
        };

        [Test]
        public void TheOutwardGradientOfASplineHIsItsSlopeAtTheEnd()
        {
            var spline = SplineH();
            var tile = new OmsiTileSummary();
            Assert.AreEqual(-2.0, new OmsiSplineEnd(tile, spline, true).OutwardGradientPercent, 1e-9);
            // Backwards from the start: the road climbs 2 % into the spline, so it falls 2 % leaving it.
            Assert.AreEqual(-2.0, new OmsiSplineEnd(tile, spline, false).OutwardGradientPercent, 1e-9);
            Assert.AreEqual(9.0, new OmsiSplineEnd(tile, spline, true).Height, 1e-12);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CuttingBackASplineHKeepsTheFarEndAndMeetsTheCutHeight(bool atEnd)
        {
            var spline = SplineH();
            var cutAt = atEnd ? 60.0 : 20.0;
            var cutHeight = spline.HeightAt(cutAt);
            Assert.Greater(Math.Abs(cutHeight - (5.0 + cutAt * (2 - cutAt / 40.0) / 100.0)), 0.5, "The cubic differs from the gradients' integral.");
            var geometry = OmsiSplineEditing.CutBack(new OmsiSplineEnd(new OmsiTileSummary(), spline, atEnd), 20.0, cutHeight);
            var cut = geometry.Preview();
            Assert.AreEqual(60.0, cut.LengthMeters, 1e-12);
            if (atEnd)
            {
                Assert.AreEqual(5.0, cut.Height, 1e-12);
                Assert.AreEqual(2.0, cut.GradientStartPercent, 1e-9);
                Assert.AreEqual(cutHeight, cut.EndHeight, 1e-9);
                Assert.AreEqual(cutHeight, cut.HeightAt(60), 1e-9);
            }
            else
            {
                Assert.AreEqual(cutHeight, cut.Height, 1e-12);
                Assert.AreEqual(-2.0, cut.GradientEndPercent, 1e-9);
                Assert.AreEqual(50.0, geometry.LocalX, 1e-9);
                Assert.AreEqual(70.0, geometry.LocalY, 1e-9);
                Assert.AreEqual(9.0, cut.EndHeight, 1e-9);
                Assert.AreEqual(9.0, cut.HeightAt(60), 1e-9);
            }
        }

        [Test]
        public void TheRayPickerHitsASaggingSplineWhereItIsDrawn()
        {
            // A plain spline 100 m north that falls 4 % and climbs back 4 %: 1 m lower in the middle than at both ends.
            var spline = new OmsiSplineRecord
            {
                LocalX = 0, LocalY = 0, Height = 10, EndHeight = 10, GradientStartPercent = -4, GradientEndPercent = 4, LengthMeters = 100
            };
            Assert.AreEqual(9.0, spline.HeightAt(50), 1e-12);
            var count = 13;
            double[] x = new double[count], y = new double[count], heights = new double[count];
            for (var index = 0; index < count; index++)
            {
                y[index] = 100.0 * index / (count - 1);
                heights[index] = spline.HeightAt(100.0 * index / (count - 1));
            }
            var ribbon = new OmsiSplineRibbon("road", x, y, heights, -3, 3, 0.1);
            Assert.AreEqual(9.1, ribbon.MinHeight, 1e-9);
            // Straight down onto the middle: the hit lies on the drawn surface 9.1 m high, not at the ends' 10.1 m.
            var ribbons = new[] { ribbon };
            Assert.AreSame(ribbon, OmsiSplineRayPicker.Pick(ribbons, 0, 50, 50, 0, -1, 0, 1000, 0, 0, out var distance));
            Assert.AreEqual(50 - 9.1, distance, 1e-6);
        }
    }
}
