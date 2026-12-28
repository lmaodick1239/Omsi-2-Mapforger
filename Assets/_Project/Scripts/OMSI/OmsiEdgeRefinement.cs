using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// Splits the longest edge of a triangulation in both its triangles until no edge is longer than a limit, the triangulation staying
    /// conforming (the refinement of a road piece's surfaces, <see cref="OmsiRoadPieceGenerator"/>). The edge split each time is the one a
    /// scan over the triangles in list order, corner by corner, picks: the first edge longer than the longest before it by more than
    /// <see cref="Tolerance"/> (squared lengths). A tree of the longest edge per range of triangles skips every range that cannot change that
    /// scan's pick, so the pick and the order of the triangles are those of the plain scan, without its quadratic cost on a large surface.
    /// </summary>
    internal sealed class OmsiEdgeRefinement
    {
        /// <summary>How much longer (squared) an edge must be than the longest one before it to be picked instead.</summary>
        internal const double Tolerance = 1e-12;

        private readonly List<OmsiPiecePoint> points;
        private readonly List<int[]> triangles;
        private readonly double limit;

        // The squared length of the longest edge per node; leaves at capacity + triangle index, -infinity past the last triangle.
        private double[] longest;
        private int capacity;

        private double bestLength;
        private int bestA, bestB;
        private readonly List<int> sharing = new List<int>(2);

        private OmsiEdgeRefinement(List<OmsiPiecePoint> points, List<int[]> triangles, double limit)
        {
            this.points = points;
            this.triangles = triangles;
            this.limit = limit;
            Rebuild();
        }

        /// <summary>
        /// Refines <paramref name="triangles"/> (index triples into <paramref name="points"/>) until no edge is longer than the square root of
        /// <paramref name="squaredLimit"/>: the new point of a split edge comes from <paramref name="middleOf"/> (its two ends, in the order the
        /// scan met them) and goes on at the end of <paramref name="points"/>; of the edge's two triangles, from the later one in the list to
        /// the earlier, each is cut in place into (a, middle, c) and its other half (middle, b, c) is added at the end. False when
        /// <paramref name="maximumSplits"/> splits did not finish it.
        /// </summary>
        public static bool Refine(List<OmsiPiecePoint> points, List<int[]> triangles, double squaredLimit,
            Func<OmsiPiecePoint, OmsiPiecePoint, OmsiPiecePoint> middleOf, int maximumSplits)
        {
            if (points == null)
                throw new ArgumentNullException(nameof(points));
            if (triangles == null)
                throw new ArgumentNullException(nameof(triangles));
            if (middleOf == null)
                throw new ArgumentNullException(nameof(middleOf));
            var refinement = new OmsiEdgeRefinement(points, triangles, squaredLimit);
            for (var split = 0; split < maximumSplits; split++)
            {
                if (!refinement.FindLongest())
                    return true;
                refinement.Split(middleOf);
            }
            return false;
        }

        private bool FindLongest()
        {
            bestLength = limit;
            bestA = bestB = -1;
            Scan(1);
            return bestA >= 0;
        }

        private void Scan(int node)
        {
            // A range whose longest edge is not longer than the pick so far by the tolerance changes nothing, edge by edge as in order.
            if (!(longest[node] > bestLength + Tolerance))
                return;
            if (node >= capacity)
            {
                var triangle = triangles[node - capacity];
                for (var corner = 0; corner < 3; corner++)
                {
                    var a = triangle[corner];
                    var b = triangle[(corner + 1) % 3];
                    var square = Square(a, b);
                    if (square > bestLength + Tolerance)
                    {
                        bestLength = square;
                        bestA = a;
                        bestB = b;
                    }
                }
                return;
            }
            Scan(node * 2);
            Scan(node * 2 + 1);
        }

        private void Split(Func<OmsiPiecePoint, OmsiPiecePoint, OmsiPiecePoint> middleOf)
        {
            points.Add(middleOf(points[bestA], points[bestB]));
            var middle = points.Count - 1;
            // Both triangles sharing the edge hold it as their longest edge or a longer one; the edge's square is the same either way round.
            sharing.Clear();
            Collect(1);
            for (var slot = sharing.Count - 1; slot >= 0; slot--)
            {
                var index = sharing[slot];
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
                    Update(index);
                    if (triangles.Count > capacity)
                        Rebuild();
                    else
                        Update(triangles.Count - 1);
                    break;
                }
            }
        }

        private void Collect(int node)
        {
            if (!(longest[node] >= bestLength))
                return;
            if (node >= capacity)
            {
                var triangle = triangles[node - capacity];
                for (var corner = 0; corner < 3; corner++)
                {
                    var a = triangle[corner];
                    var b = triangle[(corner + 1) % 3];
                    if (a == bestA && b == bestB || a == bestB && b == bestA)
                    {
                        sharing.Add(node - capacity);
                        return;
                    }
                }
                return;
            }
            Collect(node * 2);
            Collect(node * 2 + 1);
        }

        private void Rebuild()
        {
            capacity = 1;
            while (capacity < triangles.Count)
                capacity *= 2;
            longest = new double[capacity * 2];
            for (var index = 0; index < capacity; index++)
                longest[capacity + index] = index < triangles.Count ? Longest(triangles[index]) : double.NegativeInfinity;
            for (var node = capacity - 1; node >= 1; node--)
                longest[node] = Math.Max(longest[node * 2], longest[node * 2 + 1]);
        }

        private void Update(int index)
        {
            var node = capacity + index;
            longest[node] = Longest(triangles[index]);
            for (node /= 2; node >= 1; node /= 2)
                longest[node] = Math.Max(longest[node * 2], longest[node * 2 + 1]);
        }

        /// <summary>The squared length of a triangle's longest edge; an edge that is not a number counts for nothing, as in the scan.</summary>
        private double Longest(int[] triangle)
        {
            var result = double.NegativeInfinity;
            for (var corner = 0; corner < 3; corner++)
            {
                var square = Square(triangle[corner], triangle[(corner + 1) % 3]);
                if (square > result)
                    result = square;
            }
            return result;
        }

        private double Square(int a, int b)
        {
            var dx = points[a].X - points[b].X;
            var dy = points[a].Y - points[b].Y;
            return dx * dx + dy * dy;
        }
    }
}
