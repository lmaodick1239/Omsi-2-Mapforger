using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The faster paths of a marking edit at a road piece give what the plain ones gave, bit for bit: the refinement of a surface by its
    /// longest edge (<see cref="OmsiEdgeRefinement"/>), the numbers of a written model (<see cref="OmsiXWriter"/>) and the numbers of a
    /// parsed one (<see cref="OmsiXMesh"/>).
    /// </summary>
    public sealed class OmsiMarkingEditSpeedTests
    {
        // ---- Refinement ----

        [Test]
        public void RefinementSplitsTheEdgesThePlainScanSplitsInItsOrder()
        {
            var random = new Random(4711);
            for (var round = 0; round < 60; round++)
            {
                var (points, triangles) = Fan(random, 3 + random.Next(30), round % 3 == 0);
                var limit = round % 2 == 0 ? 4.0 : 1.0 + random.NextDouble() * 3.0;
                var expectedPoints = new List<OmsiPiecePoint>(points);
                var expectedTriangles = Copy(triangles);
                Assert.IsTrue(RefineByScan(expectedPoints, expectedTriangles, limit, Middle, 200000));

                Assert.IsTrue(OmsiEdgeRefinement.Refine(points, triangles, limit, Middle, 200000));

                AssertSame(expectedPoints, expectedTriangles, points, triangles, "round " + round);
            }
        }

        [Test]
        public void RefinementKeepsTheScansChoiceAmongNearlyEqualEdges()
        {
            // A grid of squares split along both diagonals now and then, nudged by less than the tolerance: many edges are equal or a few
            // units in the last place apart, where the scan takes the first one it meets unless a later one is longer by the tolerance.
            var random = new Random(17);
            for (var round = 0; round < 20; round++)
            {
                var points = new List<OmsiPiecePoint>();
                var size = 3 + round % 4;
                for (var row = 0; row <= size; row++)
                    for (var column = 0; column <= size; column++)
                    {
                        var nudge = (random.Next(5) - 2) * 1e-14;
                        points.Add(new OmsiPiecePoint(0.0, 0.0, column * 3.0 + nudge, row * 3.0 - nudge, random.NextDouble()));
                    }
                var triangles = new List<int[]>();
                for (var row = 0; row < size; row++)
                    for (var column = 0; column < size; column++)
                    {
                        var a = row * (size + 1) + column;
                        var b = a + 1;
                        var c = a + size + 1;
                        var d = c + 1;
                        if (random.Next(2) == 0)
                        {
                            triangles.Add(new[] { a, b, d });
                            triangles.Add(new[] { a, d, c });
                        }
                        else
                        {
                            triangles.Add(new[] { a, b, c });
                            triangles.Add(new[] { b, d, c });
                        }
                    }
                var expectedPoints = new List<OmsiPiecePoint>(points);
                var expectedTriangles = Copy(triangles);
                Assert.IsTrue(RefineByScan(expectedPoints, expectedTriangles, 4.0, Middle, 200000));

                Assert.IsTrue(OmsiEdgeRefinement.Refine(points, triangles, 4.0, Middle, 200000));

                AssertSame(expectedPoints, expectedTriangles, points, triangles, "round " + round);
            }
        }

        [Test]
        public void RefinementKeepsTheScansChoiceWhereTheToleranceIsNotTransitive()
        {
            // Eight separate triangles in list order, each with one long edge (at a different corner each time) whose squared length rises
            // by about 0.6e-12 from one triangle to the next: one step stays within the tolerance, two steps go beyond it. So the scan picks
            // triangles 0, 2, 4 and 6 in turn and splits 6 first, not the longest edge in 7, which it takes next (over 4, as 5 is skipped).
            // The chain runs across leaves and ranges of the tree (eight leaves, three levels above them, one more after the first split).
            const int count = 8;
            var points = new List<OmsiPiecePoint>();
            var triangles = new List<int[]>();
            var squares = new double[count];
            for (var index = 0; index < count; index++)
            {
                var length = 3.0 + index * 1e-13;
                var y = index * 10.0;
                var a = points.Count;
                points.Add(new OmsiPiecePoint(y, 0.0, 0.0, y, 0.1 * index));
                points.Add(new OmsiPiecePoint(y, length, length, y, 0.2));
                points.Add(new OmsiPiecePoint(y + 0.5, length / 2.0, length / 2.0, y + 0.5, 0.3));
                var corners = new[] { a, a + 1, a + 2 };
                var turn = index % 3;
                triangles.Add(new[] { corners[(3 - turn) % 3], corners[(4 - turn) % 3], corners[(5 - turn) % 3] });
                var dx = points[a].X - points[a + 1].X;
                var dy = points[a].Y - points[a + 1].Y;
                squares[index] = dx * dx + dy * dy;
            }
            // The squares as the refinement computes them, after rounding: each one step above the one before by less than the tolerance,
            // two steps above it by more, and every other edge under the limit.
            for (var index = 1; index < count; index++)
            {
                var step = squares[index] - squares[index - 1];
                Assert.That(step, Is.GreaterThan(0.5e-12).And.LessThan(0.7e-12), "step to triangle " + index);
                Assert.That(step, Is.LessThan(OmsiEdgeRefinement.Tolerance), "step to triangle " + index);
                if (index >= 2)
                    Assert.That(squares[index] - squares[index - 2], Is.GreaterThan(OmsiEdgeRefinement.Tolerance), "two steps to triangle " + index);
            }
            const double limit = 4.0;
            Assert.That(0.5 * 0.5 + 1.5 * 1.5, Is.LessThan(limit));

            // The scan's first split is the edge of triangle 6, although the one of triangle 7 is longer.
            var firstPoints = new List<OmsiPiecePoint>(points);
            Assert.IsFalse(RefineByScan(firstPoints, Copy(triangles), limit, Middle, 1));
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(points[3 * 6 + 1].X / 2.0), BitConverter.DoubleToInt64Bits(firstPoints[firstPoints.Count - 1].X));
            Assert.AreEqual(60.0, firstPoints[firstPoints.Count - 1].Y);

            var expectedPoints = new List<OmsiPiecePoint>(points);
            var expectedTriangles = Copy(triangles);
            Assert.IsTrue(RefineByScan(expectedPoints, expectedTriangles, limit, Middle, 1000));
            Assert.AreEqual(points.Count + count, expectedPoints.Count);

            Assert.IsTrue(OmsiEdgeRefinement.Refine(points, triangles, limit, Middle, 1000));

            AssertSame(expectedPoints, expectedTriangles, points, triangles, "tolerance chain");
        }

        [Test]
        public void RefinementStopsAfterTheGivenSplitsAsTheScanDid()
        {
            var (points, triangles) = Fan(new Random(3), 12, false);
            var expectedPoints = new List<OmsiPiecePoint>(points);
            var expectedTriangles = Copy(triangles);
            Assert.IsFalse(RefineByScan(expectedPoints, expectedTriangles, 0.25, Middle, 25));

            Assert.IsFalse(OmsiEdgeRefinement.Refine(points, triangles, 0.25, Middle, 25));

            AssertSame(expectedPoints, expectedTriangles, points, triangles, "after 25 splits");
        }

        [Test]
        public void RefinementLeavesShortEdgesAndEmptyListsAlone()
        {
            var points = new List<OmsiPiecePoint> { Point(0, 0), Point(1, 0), Point(0, 1) };
            var triangles = new List<int[]> { new[] { 0, 1, 2 } };
            Assert.IsTrue(OmsiEdgeRefinement.Refine(points, triangles, 4.0, Middle, 10));
            Assert.AreEqual(3, points.Count);
            Assert.AreEqual(1, triangles.Count);

            Assert.IsTrue(OmsiEdgeRefinement.Refine(new List<OmsiPiecePoint>(), new List<int[]>(), 4.0, Middle, 10));
        }

        /// <summary>The refinement as it was: a scan over every triangle for the longest edge, then over every triangle for its two halves.</summary>
        private static bool RefineByScan(List<OmsiPiecePoint> points, List<int[]> triangles, double limit,
            Func<OmsiPiecePoint, OmsiPiecePoint, OmsiPiecePoint> middleOf, int maximumSplits)
        {
            for (var guard = 0; guard < maximumSplits; guard++)
            {
                var bestLength = limit;
                int bestA = -1, bestB = -1;
                foreach (var triangle in triangles)
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var a = triangle[corner];
                        var b = triangle[(corner + 1) % 3];
                        var dx = points[a].X - points[b].X;
                        var dy = points[a].Y - points[b].Y;
                        var square = dx * dx + dy * dy;
                        if (square > bestLength + 1e-12)
                        {
                            bestLength = square;
                            bestA = a;
                            bestB = b;
                        }
                    }
                if (bestA < 0)
                    return true;
                points.Add(middleOf(points[bestA], points[bestB]));
                var middle = points.Count - 1;
                for (var index = triangles.Count - 1; index >= 0; index--)
                {
                    var triangle = triangles[index];
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var a = triangle[corner];
                        var b = triangle[(corner + 1) % 3];
                        if (!(a == bestA && b == bestB || a == bestB && b == bestA))
                            continue;
                        var c = triangle[(corner + 2) % 3];
                        triangles[index] = new[] { a, middle, c };
                        triangles.Add(new[] { middle, b, c });
                        break;
                    }
                }
            }
            return false;
        }

        private static OmsiPiecePoint Middle(OmsiPiecePoint a, OmsiPiecePoint b)
        {
            double x = (a.X + b.X) * 0.5, y = (a.Y + b.Y) * 0.5;
            return new OmsiPiecePoint(y, x, x, y, (a.H + b.H) * 0.5 + Math.Sin(x) * 0.01);
        }

        private static OmsiPiecePoint Point(double x, double y) => new OmsiPiecePoint(y, x, x, y, 0.0);

        /// <summary>A fan round a random star-shaped ring, as a surface's ring is triangulated; with <paramref name="round"/> the ring is a regular polygon, whose edges tie.</summary>
        private static (List<OmsiPiecePoint>, List<int[]>) Fan(Random random, int corners, bool round)
        {
            var points = new List<OmsiPiecePoint> { Point(0.0, 0.0) };
            for (var corner = 0; corner < corners; corner++)
            {
                var angle = 2.0 * Math.PI * corner / corners;
                var radius = round ? 9.0 : 2.0 + random.NextDouble() * 14.0;
                points.Add(new OmsiPiecePoint(0.0, 0.0, Math.Cos(angle) * radius, Math.Sin(angle) * radius, random.NextDouble()));
            }
            var triangles = new List<int[]>();
            for (var corner = 0; corner < corners; corner++)
                triangles.Add(new[] { 0, 1 + corner, 1 + (corner + 1) % corners });
            return (points, triangles);
        }

        private static List<int[]> Copy(List<int[]> triangles)
        {
            var copy = new List<int[]>();
            foreach (var triangle in triangles)
                copy.Add((int[])triangle.Clone());
            return copy;
        }

        private static void AssertSame(List<OmsiPiecePoint> expectedPoints, List<int[]> expectedTriangles, List<OmsiPiecePoint> points, List<int[]> triangles,
            string what)
        {
            Assert.AreEqual(expectedPoints.Count, points.Count, what + ": points");
            for (var index = 0; index < points.Count; index++)
            {
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedPoints[index].X), BitConverter.DoubleToInt64Bits(points[index].X), what + ": x of point " + index);
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedPoints[index].Y), BitConverter.DoubleToInt64Bits(points[index].Y), what + ": y of point " + index);
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedPoints[index].H), BitConverter.DoubleToInt64Bits(points[index].H), what + ": h of point " + index);
            }
            Assert.AreEqual(expectedTriangles.Count, triangles.Count, what + ": triangles");
            for (var index = 0; index < triangles.Count; index++)
                CollectionAssert.AreEqual(expectedTriangles[index], triangles[index], what + ": triangle " + index);
        }

        // ---- Written numbers ----

        [Test]
        public void WrittenNumbersAreTheFormatsOwnTextAlsoWhenKnown()
        {
            var values = new List<double>
            {
                0.0, -0.0, 1.0, -1.0, 0.5, 1e-7, -1e-7, 4e-7, 5e-7, -5e-7, 0.0000005, 0.1234565, 0.1234575, 123456.7890125, -98765.4321,
                1e15, 1.7976931348623157e308, double.Epsilon, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 2.0 / 3.0, -2.0 / 3.0
            };
            var random = new Random(99);
            for (var index = 0; index < 2000; index++)
                values.Add((random.NextDouble() - 0.5) * Math.Pow(10.0, random.Next(-8, 8)));
            for (var pass = 0; pass < 2; pass++)
                foreach (var value in values)
                    Assert.AreEqual(value.ToString("0.######", CultureInfo.InvariantCulture), OmsiXWriter.Number(value), "pass " + pass + ", " + value.ToString("R", CultureInfo.InvariantCulture));
        }

        [Test]
        public void WrittenNumbersStayRightWhenTheirStoreStartsAgain()
        {
            // The store is the thread's own; when it is full the next new number starts a new one, so the full one's arrays are let go.
            var store = typeof(OmsiXWriter).GetField("numbers", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(store);
            var random = new Random(5);
            var values = new List<double>();
            for (var index = 0; index < OmsiXWriter.NumberCacheSize + 1000; index++)
                values.Add(random.NextDouble() * 1000.0 - 500.0);
            var restarts = 0;
            var before = store.GetValue(null);
            foreach (var value in values)
            {
                Assert.AreEqual(value.ToString("0.######", CultureInfo.InvariantCulture), OmsiXWriter.Number(value));
                var now = (Dictionary<long, string>)store.GetValue(null);
                Assert.That(now.Count, Is.LessThanOrEqualTo(OmsiXWriter.NumberCacheSize));
                if (before != null && !ReferenceEquals(before, now))
                {
                    restarts++;
                    Assert.AreEqual(OmsiXWriter.NumberCacheSize, ((Dictionary<long, string>)before).Count, "the old store was full");
                    Assert.AreEqual(1, now.Count, "the new store holds the new number alone");
                }
                before = now;
            }
            Assert.That(restarts, Is.GreaterThanOrEqualTo(1));
            for (var index = 0; index < 1000; index++)
                Assert.AreEqual(values[index].ToString("0.######", CultureInfo.InvariantCulture), OmsiXWriter.Number(values[index]));
        }

        [Test]
        public void AModelWrittenTwiceIsTheSameText()
        {
            var mesh = new OmsiGeneratedMesh { Texture = "texture.bmp" };
            var random = new Random(8);
            for (var index = 0; index < 300; index++)
            {
                mesh.Positions.Add(random.NextDouble() * 50.0);
                mesh.Positions.Add(random.NextDouble() * 0.3);
                mesh.Positions.Add(random.NextDouble() * -50.0);
                mesh.Uvs.Add(random.NextDouble());
                mesh.Uvs.Add(random.NextDouble() * 9.0);
            }
            for (var index = 0; index + 2 < 300; index++)
                mesh.Triangles.AddRange(new[] { index, index + 1, index + 2 });
            var first = OmsiXWriter.Write(new[] { mesh });
            var second = OmsiXWriter.Write(new[] { mesh });
            Assert.AreEqual(first, second);
            StringAssert.Contains(mesh.Positions[0].ToString("0.######", CultureInfo.InvariantCulture) + ";", first);
        }

        // ---- Parsed numbers ----

        [Test]
        public void ParsedNumbersAreTheParsersOwnValuesAlsoWhenRepeated()
        {
            var numbers = new[] { "0", "-0", "007", "1", "-1", "123456789", "1234567890", "999999999", "1000000000", "123456789012345678901", "+5","0.5", "-0.000001", "1e-3", "2E+2", "3.25", "-3.25", "0.1", "0.1" };
            var text = new StringBuilder("xof 0302txt 0032\nMesh m {\n");
            text.Append(numbers.Length).Append(";\n");
            foreach (var number in numbers)
                text.Append(number).Append(';').Append(number).Append(';').Append(number).Append(";,\n");
            text.Append("1;\n3;0,1,2;;\n}\n");
            var mesh = OmsiXMesh.Parse(Encoding.ASCII.GetBytes(text.ToString()));

            Assert.AreEqual(numbers.Length, mesh.Positions.Count);
            for (var index = 0; index < numbers.Length; index++)
            {
                var expected = (float)double.Parse(numbers[index], NumberStyles.Float, CultureInfo.InvariantCulture);
                for (var axis = 0; axis < 3; axis++)
                    Assert.AreEqual(BitConverter.ToInt32(BitConverter.GetBytes(expected), 0), BitConverter.ToInt32(BitConverter.GetBytes(mesh.Positions[index][axis]), 0),
                        numbers[index] + " axis " + axis);
            }
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, mesh.TriangleIndices);
        }

        [Test]
        public void ParsingStillRefusesWhatIsNoNumber()
        {
            var text = "xof 0302txt 0032\nMesh m {\n1;\n1.5;abc;2;;\n1;\n3;0,0,0;;\n}\n";
            Assert.Throws<InvalidDataException>(() => OmsiXMesh.Parse(Encoding.ASCII.GetBytes(text)));
        }
    }
}
