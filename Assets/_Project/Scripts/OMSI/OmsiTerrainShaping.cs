using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>How the terrain is fitted to a road.</summary>
    public sealed class OmsiTerrainShapeSettings
    {
        /// <summary>
        /// Beside the road the terrain stays at the height of the profile's edge, such as the top of a kerb, for this many
        /// metres before slopes begin, and at least one diagonal of the terrain grid: every grid triangle that reaches over
        /// the pavement then lies flat, rather than rising through it towards a slope. OMSI's own aligned roads in
        /// Berlin-Spandau keep about 10 m flat.
        /// </summary>
        public double ShoulderMeters { get; set; } = 2.0;

        /// <summary>
        /// Under the road and on the shoulder the terrain lies this far below the profile's edge, so where it reaches under
        /// the pavement it does not flicker with it; OMSI closes its cut up to the edge with a step this small.
        /// </summary>
        public double BelowEdgeMeters { get; set; } = 0.05;

        /// <summary>
        /// Under a road surface the terrain lies at least this far below it, also where a grid triangle reaches under the surface from
        /// beside it. openOMSI fits the ground to aligned roads and only caps it 3 mm under the surface, checking the corners; without
        /// alignment it draws the raw grid of 5 m triangles. 15 cm covers a kerb's height, the difference between how the editor and
        /// openOMSI sample a curve's height, and depth precision at a distance, yet stays hidden by the road's edge (ADR 107).
        /// </summary>
        public double BelowSurfaceMeters { get; set; } = 0.15;

        /// <summary>Embankments and cuttings rise one metre over this many metres from the shoulder (1:1.5).</summary>
        public double SlopeRatio { get; set; } = 1.5;

        /// <summary>Terrain further than this from the road edge is never changed.</summary>
        public double MaximumReachMeters { get; set; } = 40.0;
    }

    /// <summary>A spline the terrain is fitted to, in world metres, with the cross-section of its profile.</summary>
    public sealed class OmsiShapedRoad
    {
        public OmsiShapedRoad(OmsiTileSummary tile, OmsiSplineRecord spline, OmsiSplineProfile profile, double tileSizeMeters)
        {
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            Spline = spline ?? throw new ArgumentNullException(nameof(spline));
            TileX = tile.X;
            TileY = tile.Y;
            TileSizeMeters = tileSizeMeters;
            if (profile != null && profile.RightEdge - profile.LeftEdge > 0.0)
            {
                // A mirrored profile is turned over: its left edge lies on the right.
                Left = spline.IsMirrored ? -profile.RightEdge : profile.LeftEdge;
                Right = spline.IsMirrored ? -profile.LeftEdge : profile.RightEdge;
                EdgeHeight = profile.EdgeHeight;
                HalfCantWidth = profile.HalfCantWidth ?? Math.Max(-profile.LeftEdge, profile.RightEdge);
                ReadCrossSection(profile, spline.IsMirrored);
            }
            else
            {
                Left = -2.0;
                Right = 2.0;
                EdgeHeight = 0.0;
                HalfCantWidth = 2.0;
            }
            var count = Math.Max(2, (int)Math.Ceiling(spline.LengthMeters));
            Points = new OmsiMapPoint[count + 1];
            Headings = new double[count + 1];
            for (var index = 0; index <= count; index++)
            {
                OmsiMapGeometry.GetLocalFrameAt(spline, spline.LengthMeters * index / count, out var position, out var heading);
                Points[index] = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, position.X, position.Y, tileSizeMeters);
                Headings[index] = heading;
            }
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var point in Points)
            {
                minX = Math.Min(minX, point.X);
                minY = Math.Min(minY, point.Y);
                maxX = Math.Max(maxX, point.X);
                maxY = Math.Max(maxY, point.Y);
            }
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }

        public OmsiSplineRecord Spline { get; }

        /// <summary>The edges of the cross-section, metres right of the spline; the left edge is negative.</summary>
        public double Left { get; }

        public double Right { get; }

        public double EdgeHeight { get; }

        /// <summary>How far out from the centre line the spline's cant lifts the cross-section (ADR 083).</summary>
        public double HalfCantWidth { get; }

        /// <summary>
        /// True when the start lies on a connection point of an object, such as a junction: the object goes on from there,
        /// so the terrain beyond the start is left as it is.
        /// </summary>
        public bool StartsAtObject { get; set; }

        /// <summary>The same for the end.</summary>
        public bool EndsAtObject { get; set; }

        /// <summary>The centre line, one point per metre or less.</summary>
        internal OmsiMapPoint[] Points { get; }

        internal double[] Headings { get; }

        internal double MinX { get; }
        internal double MinY { get; }
        internal double MaxX { get; }
        internal double MaxY { get; }

        public double HalfWidth => Math.Max(-Left, Right);

        /// <summary>The lowest point of the cross-section above the spline, such as the carriageway beside raised kerbs.</summary>
        public double LowestHeight { get; private set; }

        /// <summary>Segments of the cross-section as lateral from, height from, lateral to, height to; turned over when mirrored.</summary>
        private double[] segments = new double[0];

        /// <summary>Lateral places to sample the surface at: every corner of the cross-section and every quarter metre in between.</summary>
        private double[] laterals = new double[0];

        private void ReadCrossSection(OmsiSplineProfile profile, bool mirrored)
        {
            var lowest = double.MaxValue;
            foreach (var strip in profile.Strips)
                foreach (var point in strip.Points)
                    lowest = Math.Min(lowest, point.Height);
            LowestHeight = lowest == double.MaxValue ? 0.0 : lowest;
            // Parts of the cross-section more than a metre above its lowest point, such as walls, fences or wires, are no surface the
            // ground lies under.
            var list = new List<double>();
            var places = new SortedSet<double>();
            foreach (var strip in profile.Strips)
                for (var index = 0; index + 1 < strip.Points.Count; index++)
                {
                    var a = strip.Points[index];
                    var b = strip.Points[index + 1];
                    if (a.Height > LowestHeight + 1.0 || b.Height > LowestHeight + 1.0)
                        continue;
                    var ax = mirrored ? -a.X : a.X;
                    var bx = mirrored ? -b.X : b.X;
                    list.Add(ax);
                    list.Add(a.Height);
                    list.Add(bx);
                    list.Add(b.Height);
                    places.Add(ax);
                    places.Add(bx);
                }
            segments = list.ToArray();
            for (var lateral = Math.Ceiling(Left * 4.0) / 4.0; lateral < Right; lateral += 0.25)
                places.Add(lateral);
            places.Add(Left);
            places.Add(Right);
            laterals = new List<double>(places).ToArray();
        }

        /// <summary>
        /// The lowest height of the cross-section above the spline at a lateral place, such as the carriageway at a kerb's upright face;
        /// the lowest of the whole cross-section where none of its surfaces lies over the place.
        /// </summary>
        internal double LowestAt(double lateral)
        {
            double? lowest = null;
            for (var at = 0; at < segments.Length; at += 4)
            {
                double ax = segments[at], ah = segments[at + 1], bx = segments[at + 2], bh = segments[at + 3];
                if (lateral < Math.Min(ax, bx) - 1e-6 || lateral > Math.Max(ax, bx) + 1e-6)
                    continue;
                var height = Math.Abs(bx - ax) < 1e-9 ? Math.Min(ah, bh) : ah + (bh - ah) * (lateral - ax) / (bx - ax);
                if (!lowest.HasValue || height < lowest.Value)
                    lowest = height;
            }
            return lowest ?? LowestHeight;
        }

        /// <summary>
        /// Calls <paramref name="sample"/> with world x, y and the height of the road surface, at every corner of the cross-section and every
        /// quarter metre across, every half metre along: the lowest part of the cross-section there, with the spline's gradient and cant.
        /// </summary>
        /// <remarks>
        /// The places are computed once and kept: one fitting shapes up to nine tiles with the same roads, and the frames along the spline
        /// cost most of the time. Places outside <paramref name="minX"/> to <paramref name="maxY"/> are skipped.
        /// </remarks>
        internal void SampleSurface(Action<double, double, double> sample, double minX = double.MinValue, double minY = double.MinValue,
            double maxX = double.MaxValue, double maxY = double.MaxValue)
        {
            var places = SurfacePlaces();
            for (var at = 0; at < places.Length; at += 3)
            {
                double x = places[at], y = places[at + 1];
                if (x < minX || x > maxX || y < minY || y > maxY)
                    continue;
                sample(x, y, places[at + 2]);
            }
        }

        /// <summary>World x, y and surface height of every place <see cref="SampleSurface"/> reports, computed on first use.</summary>
        private double[] surfacePlaces;

        private double[] SurfacePlaces()
        {
            if (surfacePlaces != null)
                return surfacePlaces;
            var count = Math.Max(2, (int)Math.Ceiling(Spline.LengthMeters * 2.0));
            var lows = new double[laterals.Length];
            for (var index = 0; index < laterals.Length; index++)
                lows[index] = LowestAt(laterals[index]);
            var places = new double[(count + 1) * laterals.Length * 3];
            var at = 0;
            for (var step = 0; step <= count; step++)
            {
                var along = Spline.LengthMeters * step / count;
                OmsiMapGeometry.GetLocalFrameAt(Spline, along, out var position, out var heading);
                var centre = OmsiMapGeometry.TileLocalToWorld(TileX, TileY, position.X, position.Y, TileSizeMeters);
                var cos = Math.Cos(heading);
                var sin = Math.Sin(heading);
                for (var index = 0; index < laterals.Length; index++)
                {
                    var across = laterals[index];
                    // The right-hand side of the travel direction, as the road's mesh is built (OmsiSurfaceMesh).
                    places[at++] = centre.X + cos * across;
                    places[at++] = centre.Y - sin * across;
                    places[at++] = Spline.SurfaceHeightAt(along, across, HalfCantWidth) + lows[index];
                }
            }
            return surfacePlaces = places;
        }

        /// <summary>The tile the spline lies in, for <see cref="SampleSurface"/>.</summary>
        internal int TileX { get; private set; }

        internal int TileY { get; private set; }

        internal double TileSizeMeters { get; private set; }
    }

    /// <summary>
    /// The top of an object seen from above: triangles in the object frame (x right, y forward) with a height over the object's origin at
    /// each corner. A road piece (ADR 106) has one, so the terrain follows its slope and cant instead of a plane.
    /// </summary>
    public sealed class OmsiObjectSurface
    {
        private readonly double[] corners;
        private readonly double[] bounds;

        // A grid of cells over the surface, each listing the triangles whose box (widened by CellMargin) reaches into it, in their order:
        // a point needs only the triangles of its cell, and every triangle whose box holds the point is among them. A road piece with
        // markings has thousands of triangles, and fitting the terrain asks for the surface at thousands of places.
        private const double CellMargin = 1e-6;

        // Edges within EdgeTolerance of the nearest so far tie in NearestHeight, and the highest of them counts. Passing over a box
        // is therefore only safe beyond the nearest distance plus EdgeTolerance; PruneMargin covers the rounding of the box test on
        // top of that. Changing EdgeTolerance moves the pruning limit with it.
        private const double EdgeTolerance = 1e-6;
        private const double PruneMargin = 1e-7;
        private readonly double gridX;
        private readonly double gridY;
        private readonly double cellSize;
        private readonly int columns;
        private readonly int rows;
        private readonly int[] cellStarts;
        private readonly int[] cellTriangles;

        // The boxes around runs of triangles in their order, BlockSize and BlockSize² at a time: a run whose box lies too far from a place
        // holds no triangle nearer than the tolerance beyond the nearest so far (NearestHeight).
        private const int BlockSize = 16;
        private readonly double[] blockBounds;
        private readonly double[] superBounds;

        /// <param name="corners">Three values per corner (x, y, height), nine per triangle.</param>
        public OmsiObjectSurface(IReadOnlyList<double> corners)
        {
            if (corners == null)
                throw new ArgumentNullException(nameof(corners));
            var count = corners.Count / 9;
            this.corners = new double[count * 9];
            bounds = new double[count * 4];
            for (var index = 0; index < count * 9; index++)
                this.corners[index] = corners[index];
            for (var triangle = 0; triangle < count; triangle++)
            {
                var at = triangle * 9;
                bounds[triangle * 4] = Math.Min(this.corners[at], Math.Min(this.corners[at + 3], this.corners[at + 6]));
                bounds[triangle * 4 + 1] = Math.Min(this.corners[at + 1], Math.Min(this.corners[at + 4], this.corners[at + 7]));
                bounds[triangle * 4 + 2] = Math.Max(this.corners[at], Math.Max(this.corners[at + 3], this.corners[at + 6]));
                bounds[triangle * 4 + 3] = Math.Max(this.corners[at + 1], Math.Max(this.corners[at + 4], this.corners[at + 7]));
            }
            blockBounds = Unite(bounds, BlockSize);
            superBounds = Unite(blockBounds, BlockSize);

            Bounds(out var minX, out var minY, out var maxX, out var maxY);
            if (count == 0 || !IsFinite(minX) || !IsFinite(minY) || !IsFinite(maxX) || !IsFinite(maxY))
                return;
            // About as many cells as triangles, at most 256 a side.
            gridX = minX - CellMargin;
            gridY = minY - CellMargin;
            var width = maxX - minX + 2.0 * CellMargin;
            var height = maxY - minY + 2.0 * CellMargin;
            cellSize = Math.Max(Math.Sqrt(width * height / Math.Max(1, count)), Math.Max(width, height) / 256.0);
            if (!(cellSize > 0.0))
                cellSize = 1.0;
            columns = Math.Max(1, Math.Min(256, (int)Math.Ceiling(width / cellSize)));
            rows = Math.Max(1, Math.Min(256, (int)Math.Ceiling(height / cellSize)));
            // Triangles reaching over many cells each would make the lists too long: then every triangle is looked at, as without cells.
            var entries = 0L;
            for (var triangle = 0; triangle < count; triangle++)
            {
                var box = triangle * 4;
                entries += (long)(Column(bounds[box + 2] + CellMargin) - Column(bounds[box] - CellMargin) + 1) *
                           (Row(bounds[box + 3] + CellMargin) - Row(bounds[box + 1] - CellMargin) + 1);
            }
            if (entries > Math.Max(1L << 20, 64L * count))
                return;
            var counts = new int[columns * rows + 1];
            for (var pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    cellStarts = new int[columns * rows + 1];
                    for (var cell = 0; cell < columns * rows; cell++)
                        cellStarts[cell + 1] = cellStarts[cell] + counts[cell];
                    cellTriangles = new int[cellStarts[columns * rows]];
                    Array.Clear(counts, 0, counts.Length);
                }
                for (var triangle = 0; triangle < count; triangle++)
                {
                    var box = triangle * 4;
                    var firstColumn = Column(bounds[box] - CellMargin);
                    var lastColumn = Column(bounds[box + 2] + CellMargin);
                    var firstRow = Row(bounds[box + 1] - CellMargin);
                    var lastRow = Row(bounds[box + 3] + CellMargin);
                    for (var row = firstRow; row <= lastRow; row++)
                        for (var column = firstColumn; column <= lastColumn; column++)
                        {
                            var cell = row * columns + column;
                            if (pass == 1)
                                cellTriangles[cellStarts[cell] + counts[cell]] = triangle;
                            counts[cell]++;
                        }
                }
            }
        }

        /// <summary>The boxes (lowest x and y, highest x and y) around each run of <paramref name="run"/> boxes, in their order.</summary>
        private static double[] Unite(double[] boxes, int run)
        {
            var count = boxes.Length / 4;
            var united = new double[(count + run - 1) / run * 4];
            for (var box = 0; box < count; box++)
            {
                var at = box / run * 4;
                if (box % run == 0)
                {
                    Array.Copy(boxes, box * 4, united, at, 4);
                    continue;
                }
                united[at] = Math.Min(united[at], boxes[box * 4]);
                united[at + 1] = Math.Min(united[at + 1], boxes[box * 4 + 1]);
                united[at + 2] = Math.Max(united[at + 2], boxes[box * 4 + 2]);
                united[at + 3] = Math.Max(united[at + 3], boxes[box * 4 + 3]);
            }
            return united;
        }

        /// <summary>
        /// True when the box at <paramref name="at"/> lies further than <paramref name="limit"/> from the place; false for a box with a
        /// coordinate that is not a number, which is then looked into.
        /// </summary>
        private static bool Beyond(double[] boxes, int at, double x, double y, double limit)
        {
            var outX = boxes[at] - x;
            var rightOf = x - boxes[at + 2];
            if (rightOf > outX)
                outX = rightOf;
            if (outX < 0.0)
                outX = 0.0;
            var outY = boxes[at + 1] - y;
            var above = y - boxes[at + 3];
            if (above > outY)
                outY = above;
            if (outY < 0.0)
                outY = 0.0;
            return outX * outX + outY * outY > limit * limit;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private int Column(double x)
        {
            return Math.Max(0, Math.Min(columns - 1, (int)Math.Floor((x - gridX) / cellSize)));
        }

        private int Row(double y)
        {
            return Math.Max(0, Math.Min(rows - 1, (int)Math.Floor((y - gridY) / cellSize)));
        }

        public int TriangleCount => corners.Length / 9;

        /// <summary>True when <see cref="LowestAt"/> looks only at the triangles of a place's cell, false when it looks at every triangle.</summary>
        internal bool HasGrid => cellStarts != null;

        /// <summary>The area the surface covers in the object frame: lowest x and y, highest x and y.</summary>
        public void Bounds(out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = minY = double.MaxValue;
            maxX = maxY = double.MinValue;
            for (var box = 0; box < bounds.Length; box += 4)
            {
                minX = Math.Min(minX, bounds[box]);
                minY = Math.Min(minY, bounds[box + 1]);
                maxX = Math.Max(maxX, bounds[box + 2]);
                maxY = Math.Max(maxY, bounds[box + 3]);
            }
        }

        /// <summary>
        /// The height of the surface at its point nearest to a point in the object frame, and how far that lies; on the surface the
        /// distance is zero and the height its lowest there. Where triangles meet at the nearest point, such as a pavement and the kerb
        /// beside it, the highest counts: ground beside the surface meets its outer rim. Null without triangles.
        /// </summary>
        public double? NearestHeight(double x, double y, out double distance)
        {
            distance = double.MaxValue;
            var on = LowestAt(x, y);
            if (on.HasValue)
            {
                distance = 0.0;
                return on;
            }
            double? height = null;
            var count = TriangleCount;
            for (var triangle = 0; triangle < count; triangle++)
            {
                // A triangle whose box lies further than the tolerance beyond the nearest edge so far changes nothing below: every edge of
                // it is further still, and so are those of a run of triangles whose box lies that far. The margin covers rounding; the
                // triangles are taken in their order, so the result is the same as with every triangle looked at.
                if (triangle % (BlockSize * BlockSize) == 0 && Beyond(superBounds, triangle / (BlockSize * BlockSize) * 4, x, y, distance + EdgeTolerance + PruneMargin))
                {
                    triangle += BlockSize * BlockSize - 1;
                    continue;
                }
                if (triangle % BlockSize == 0 && Beyond(blockBounds, triangle / BlockSize * 4, x, y, distance + EdgeTolerance + PruneMargin))
                {
                    triangle += BlockSize - 1;
                    continue;
                }
                if (Beyond(bounds, triangle * 4, x, y, distance + EdgeTolerance + PruneMargin))
                    continue;
                var at = triangle * 9;
                double ax = corners[at], ay = corners[at + 1], bx = corners[at + 3], by = corners[at + 4], cx = corners[at + 6], cy = corners[at + 7];
                if (Math.Abs((bx - ax) * (cy - ay) - (cx - ax) * (by - ay)) < 1e-9)
                    continue;
                for (var edge = 0; edge < 3; edge++)
                {
                    var from = at + edge * 3;
                    var to = at + (edge + 1) % 3 * 3;
                    double px = corners[from], py = corners[from + 1], qx = corners[to], qy = corners[to + 1];
                    var dx = qx - px;
                    var dy = qy - py;
                    var lengthSquared = dx * dx + dy * dy;
                    var t = lengthSquared < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - px) * dx + (y - py) * dy) / lengthSquared));
                    var ex = px + dx * t - x;
                    var ey = py + dy * t - y;
                    var reach = Math.Sqrt(ex * ex + ey * ey);
                    var value = corners[from + 2] + (corners[to + 2] - corners[from + 2]) * t;
                    if (reach < distance - EdgeTolerance)
                    {
                        distance = reach;
                        height = value;
                    }
                    else if (reach <= distance + EdgeTolerance && (!height.HasValue || value > height.Value))
                    {
                        distance = Math.Min(distance, reach);
                        height = value;
                    }
                }
            }
            return height;
        }

        /// <summary>
        /// The lowest height of the surface over a point in the object frame, such as the carriageway rather than the kerb beside it; null
        /// where no triangle lies over the point. Upright faces cover no area and do not count.
        /// </summary>
        public double? LowestAt(double x, double y)
        {
            if (cellStarts == null || !IsFinite(x) || !IsFinite(y))
                return LowestAmong(x, y, null, 0, TriangleCount);
            var cell = Row(y) * columns + Column(x);
            return LowestAmong(x, y, cellTriangles, cellStarts[cell], cellStarts[cell + 1]);
        }

        /// <summary>
        /// <see cref="LowestAt"/> over the triangles listed from <paramref name="first"/> up to <paramref name="end"/> in
        /// <paramref name="list"/>, or over the triangles of those numbers without a list.
        /// </summary>
        private double? LowestAmong(double x, double y, int[] list, int first, int end)
        {
            double? lowest = null;
            for (var entry = first; entry < end; entry++)
            {
                var triangle = list == null ? entry : list[entry];
                var box = triangle * 4;
                if (x < bounds[box] - 1e-9 || y < bounds[box + 1] - 1e-9 || x > bounds[box + 2] + 1e-9 || y > bounds[box + 3] + 1e-9)
                    continue;
                var at = triangle * 9;
                double ax = corners[at], ay = corners[at + 1], bx = corners[at + 3], by = corners[at + 4], cx = corners[at + 6], cy = corners[at + 7];
                var area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
                if (Math.Abs(area) < 1e-9)
                    continue;
                var u = ((bx - x) * (cy - y) - (cx - x) * (by - y)) / area;
                var v = ((cx - x) * (ay - y) - (ax - x) * (cy - y)) / area;
                var w = 1.0 - u - v;
                if (u < -1e-9 || v < -1e-9 || w < -1e-9)
                    continue;
                var height = u * corners[at + 2] + v * corners[at + 5] + w * corners[at + 8];
                if (!lowest.HasValue || height < lowest.Value)
                    lowest = height;
            }
            return lowest;
        }
    }

    /// <summary>
    /// A junction object the terrain is fitted to: its footprint from above in the object frame, its carriageway on the
    /// object's plane and the height of its kerbs above that plane.
    /// </summary>
    public sealed class OmsiShapedJunction
    {
        private readonly double originX;
        private readonly double originY;
        private readonly double height;
        private readonly double sinHeading;
        private readonly double cosHeading;
        private readonly double sinPitch;
        private readonly double cosPitch;
        private readonly double sinBank;
        private readonly IReadOnlyList<OmsiMapPoint[]> contours;
        private readonly OmsiObjectSurface surface;

        public OmsiShapedJunction(OmsiTileSummary tile, OmsiObjectRecord item, IReadOnlyList<OmsiMapPoint[]> contours, double edgeHeight, double tileSizeMeters,
            OmsiObjectSurface surface = null)
        {
            this.surface = surface;
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            Object = item ?? throw new ArgumentNullException(nameof(item));
            this.contours = contours ?? throw new ArgumentNullException(nameof(contours));
            EdgeHeight = edgeHeight;
            var origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, item.LocalX, item.LocalY, tileSizeMeters);
            originX = origin.X;
            originY = origin.Y;
            height = item.Height;
            sinHeading = Math.Sin(item.HeadingDegrees * Math.PI / 180.0);
            cosHeading = Math.Cos(item.HeadingDegrees * Math.PI / 180.0);
            sinPitch = Math.Sin(item.PitchDegrees * Math.PI / 180.0);
            cosPitch = Math.Cos(item.PitchDegrees * Math.PI / 180.0);
            sinBank = Math.Sin(item.BankDegrees * Math.PI / 180.0);
            var reach = 0.0;
            foreach (var contour in contours)
                foreach (var point in contour)
                    reach = Math.Max(reach, Math.Sqrt(point.X * point.X + point.Y * point.Y));
            Reach = reach;
        }

        public OmsiObjectRecord Object { get; }

        /// <summary>The kerbs above the carriageway, from the profiles the object suggests at its connection points.</summary>
        public double EdgeHeight { get; }

        /// <summary>The furthest corner of the footprint from the object's origin.</summary>
        internal double Reach { get; }

        /// <summary>True when the object's model gives its top surface, as for road pieces (ADR 106).</summary>
        internal bool HasSurface => surface != null && surface.TriangleCount > 0;

        internal double OriginX => originX;
        internal double OriginY => originY;

        /// <summary>
        /// Metres outside the footprint, zero or less inside it, and the height of the object's plane at a world position.
        /// </summary>
        internal bool Locate(double x, double y, out double outside, out double planeHeight)
        {
            return Locate(x, y, out outside, out planeHeight, out _);
        }

        /// <summary>
        /// As <see cref="Locate(double, double, out double, out double)"/>, with the height of the surface's nearest point, such as the
        /// top of the kerb at the piece's rim nearest a place beside it; null without a surface.
        /// </summary>
        internal bool Locate(double x, double y, out double outside, out double planeHeight, out double? rimHeight)
        {
            return Locate(x, y, double.PositiveInfinity, out outside, out planeHeight, out rimHeight);
        }

        /// <summary>
        /// As <see cref="Locate(double, double, out double, out double, out double?)"/>; further than <paramref name="rimWithin"/> outside
        /// the footprint the rim is not looked for and stays null, where the fit does not use it.
        /// </summary>
        internal bool Locate(double x, double y, double rimWithin, out double outside, out double planeHeight, out double? rimHeight)
        {
            outside = 0.0;
            planeHeight = 0.0;
            rimHeight = null;
            if (contours.Count == 0)
                return false;
            // Into the object frame: x right, y forward; heading turns clockwise from north.
            var east = x - originX;
            var north = y - originY;
            var localX = east * cosHeading - north * sinHeading;
            var localY = east * sinHeading + north * cosHeading;
            var inside = false;
            var nearest = double.MaxValue;
            foreach (var contour in contours)
                for (int index = 0, previous = contour.Length - 1; index < contour.Length; previous = index++)
                {
                    var a = contour[previous];
                    var b = contour[index];
                    if ((a.Y > localY) != (b.Y > localY) && localX < a.X + (localY - a.Y) * (b.X - a.X) / (b.Y - a.Y))
                        inside = !inside;
                    nearest = Math.Min(nearest, SegmentDistance(localX, localY, a, b));
                }
            outside = inside ? -nearest : nearest;
            // The same turns as the object: bank lifts its right side, then pitch lowers its front.
            planeHeight = height + localX * sinBank * cosPitch - localY * sinPitch;
            // A road piece follows the main road's slope and cant: where its surface lies over the point, its lowest top counts instead.
            var top = surface?.LowestAt(localX, localY);
            if (top.HasValue && sinPitch == 0.0 && sinBank == 0.0)
                planeHeight = height + top.Value;
            if (HasSurface && sinPitch == 0.0 && sinBank == 0.0 && !(outside > rimWithin))
            {
                var rim = surface.NearestHeight(localX, localY, out _);
                if (rim.HasValue)
                    rimHeight = height + rim.Value;
            }
            return true;
        }

        /// <summary>
        /// Calls <paramref name="sample"/> with world x, y and the height of the surface every half metre over it, for the ground to stay
        /// below; nothing without a surface.
        /// </summary>
        internal void SampleSurface(Action<double, double, double> sample)
        {
            if (!HasSurface)
                return;
            surface.Bounds(out var minX, out var minY, out var maxX, out var maxY);
            const double spacing = 0.5;
            var columns = (int)Math.Ceiling((maxX - minX) / spacing);
            var rows = (int)Math.Ceiling((maxY - minY) / spacing);
            for (var row = 0; row <= rows; row++)
                for (var column = 0; column <= columns; column++)
                {
                    var localX = Math.Min(maxX, minX + column * spacing);
                    var localY = Math.Min(maxY, minY + row * spacing);
                    var top = surface.LowestAt(localX, localY);
                    if (!top.HasValue)
                        continue;
                    // Back from the object frame: the inverse of the turn in Locate.
                    var east = localX * cosHeading + localY * sinHeading;
                    var north = -localX * sinHeading + localY * cosHeading;
                    sample(originX + east, originY + north, height + localX * sinBank * cosPitch - localY * sinPitch + top.Value);
                }
        }

        private static double SegmentDistance(double x, double y, OmsiMapPoint a, OmsiMapPoint b)
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var lengthSquared = dx * dx + dy * dy;
            var t = lengthSquared < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a.X) * dx + (y - a.Y) * dy) / lengthSquared));
            var px = a.X + dx * t - x;
            var py = a.Y + dy * t - y;
            return Math.Sqrt(px * px + py * py);
        }
    }

    /// <summary>
    /// Fits the terrain heights of a tile to roads without touching anything else: under a road the terrain lies
    /// <see cref="OmsiTerrainShapeSettings.BelowSurfaceMeters"/> below the lowest part of the cross-section there, such as the
    /// carriageway beside raised kerbs, and on a shoulder beside it just below the profile's edge. openOMSI fits the ground to roads
    /// marked with [spline_terrain_align_2] instead of cutting it away and draws the raw grid under other roads (ADR 107), so
    /// afterwards every corner of a grid cell that a road surface lies over is kept below that surface: no grid triangle rises
    /// through the road, whichever diagonal splits the cell. Further out the terrain is kept within a slope from the
    /// shoulder, which cuts into higher ground and builds an embankment over lower ground, and beyond it stays as it was. A
    /// grid point under any road takes that road's height, so slopes of neighbouring pieces never lift or lower it; the
    /// result depends only on the base terrain and the roads. Where a road ends on a connection point of an object, such as a
    /// junction, the object goes on with the carriageway at the height of the spline: the terrain beyond that end stays as it
    /// is, and under the road within a grid diagonal of it the terrain lies below the spline, so no grid triangle reaching
    /// into the object rises above its carriageway. An open end, joined to nothing, is fitted the same way under the road
    /// and the slopes beyond it start at the carriageway, not the kerbs. A junction object joined by such a road is fitted like a road whose
    /// carriageway is the object's footprint: below it the terrain lies just under the object's plane, beside it on a
    /// shoulder at its kerbs, with slopes beyond. A road piece with a surface (ADR 106) is fitted to that surface instead: below it
    /// under its lowest top, beside it at the height of its nearest rim, so the ground follows the piece's slope.
    /// </summary>
    public static class OmsiTerrainShaping
    {
        /// <summary>
        /// Fits <paramref name="heights"/>, the 61 × 61 grid of tile (<paramref name="tileX"/>, <paramref name="tileY"/>),
        /// to the roads.
        /// </summary>
        /// <returns>The number of grid points that changed.</returns>
        public static int Shape(float[] heights, int tileX, int tileY, double tileSize, IEnumerable<OmsiShapedRoad> roads, OmsiTerrainShapeSettings settings,
            IEnumerable<OmsiShapedJunction> junctions = null)
        {
            if (heights == null || heights.Length != OmsiTerrain.Resolution * OmsiTerrain.Resolution)
                throw new ArgumentException("A terrain has 61 × 61 heights.", nameof(heights));
            if (roads == null)
                throw new ArgumentNullException(nameof(roads));
            settings = settings ?? new OmsiTerrainShapeSettings();
            var list = new List<OmsiShapedRoad>(roads);
            var objects = junctions == null ? new List<OmsiShapedJunction>() : new List<OmsiShapedJunction>(junctions);
            var step = tileSize / (OmsiTerrain.Resolution - 1);
            var shoulder = Math.Max(settings.ShoulderMeters, step * Math.Sqrt(2.0));
            var near = new List<Place>();
            var before = (float[])heights.Clone();
            // Grid points under a road or an object: their height is the road's, which no slope changes.
            var underRoad = new bool[heights.Length];
            for (var row = 0; row < OmsiTerrain.Resolution; row++)
            {
                var y = tileY * tileSize + row * step;
                for (var column = 0; column < OmsiTerrain.Resolution; column++)
                {
                    var x = tileX * tileSize + column * step;
                    near.Clear();
                    foreach (var road in list)
                    {
                        var reach = road.HalfWidth + settings.MaximumReachMeters;
                        if (x < road.MinX - reach || x > road.MaxX + reach || y < road.MinY - reach || y > road.MaxY + reach)
                            continue;
                        if (Locate(road, x, y, shoulder, settings, out var place))
                            near.Add(place);
                    }
                    foreach (var junction in objects)
                    {
                        var reach = junction.Reach + settings.MaximumReachMeters;
                        if (Math.Abs(x - junction.OriginX) > reach || Math.Abs(y - junction.OriginY) > reach)
                            continue;
                        if (!junction.Locate(x, y, settings.MaximumReachMeters, out var outside, out var planeHeight, out var rim) || outside > settings.MaximumReachMeters)
                            continue;
                        // A road piece's surface follows the road's slope: beside it the ground meets the rim nearest to it, not one height
                        // all round, and its kerbs are part of that surface (ADR 106). Older junctions without a surface keep their plane and kerbs.
                        if (rim.HasValue)
                            near.Add(new Place
                            {
                                Outside = outside, RoadHeight = planeHeight, EdgeHeight = rim.Value, NearObject = true, Below = settings.BelowSurfaceMeters
                            });
                        else
                            near.Add(new Place
                            {
                                Outside = outside, RoadHeight = planeHeight, EdgeHeight = planeHeight + junction.EdgeHeight, NearObject = true,
                                Below = settings.BelowEdgeMeters
                            });
                    }
                    if (near.Count == 0)
                        continue;
                    var index = row * OmsiTerrain.Resolution + column;
                    var height = (double)heights[index];
                    // Under a road: the height of the road it lies deepest inside.
                    Place under = null;
                    foreach (var place in near)
                        if (place.Outside <= 0.0 && (under == null || place.Outside < under.Outside))
                            under = place;
                    if (under != null)
                    {
                        height = under.RoadHeight - under.Below;
                        underRoad[index] = true;
                    }
                    else
                        height = Beside(near, height, shoulder, settings);
                    heights[index] = (float)height;
                }
            }
            // No grid triangle may rise through a road surface, whichever diagonal splits its cell: every corner of a cell that a surface
            // lies over stays below that surface (ADR 107).
            var west = tileX * tileSize;
            var south = tileY * tileSize;
            var capped = (float[])heights.Clone();
            void Cap(double x, double y, double surface)
            {
                // The corners of the cell the place lies in; on a grid line only those on the line, as the triangles beyond it do not reach it.
                var across = (x - west) / step;
                var up = (y - south) / step;
                int column = (int)Math.Floor(across + 1e-6), lastColumn = (int)Math.Ceiling(across - 1e-6);
                int row = (int)Math.Floor(up + 1e-6), lastRow = (int)Math.Ceiling(up - 1e-6);
                var limit = surface - settings.BelowSurfaceMeters;
                for (var corner = 0; corner < 4; corner++)
                {
                    var c = (corner & 1) == 0 ? Math.Min(column, lastColumn) : lastColumn;
                    var r = (corner >> 1) == 0 ? Math.Min(row, lastRow) : lastRow;
                    if (c < 0 || r < 0 || c >= OmsiTerrain.Resolution || r >= OmsiTerrain.Resolution)
                        continue;
                    var at = r * OmsiTerrain.Resolution + c;
                    if (heights[at] > limit)
                        heights[at] = (float)limit;
                }
            }
            foreach (var road in list)
            {
                if (road.MaxX + road.HalfWidth + step < west || road.MinX - road.HalfWidth - step > west + tileSize ||
                    road.MaxY + road.HalfWidth + step < south || road.MinY - road.HalfWidth - step > south + tileSize)
                    continue;
                // Only places in a cell of this tile reach one of its corners.
                road.SampleSurface(Cap, west - step, south - step, west + tileSize + step, south + tileSize + step);
            }
            foreach (var junction in objects)
            {
                if (Math.Abs(junction.OriginX - (west + tileSize / 2.0)) > tileSize / 2.0 + junction.Reach + step ||
                    Math.Abs(junction.OriginY - (south + tileSize / 2.0)) > tileSize / 2.0 + junction.Reach + step)
                    continue;
                junction.SampleSurface(Cap);
            }
            KeepSlopeFromCappedPoints(heights, capped, underRoad, step, settings);
            var changed = 0;
            for (var index = 0; index < heights.Length; index++)
            {
                if (Math.Abs(heights[index] - before[index]) > 1e-4)
                    changed++;
                else
                    heights[index] = before[index];
            }
            return changed;
        }

        /// <summary>
        /// The caps lower grid corners up to a cell diagonal beside a road, below the shoulder the slopes start from; in a cutting the next
        /// point out would then stand over them as a step. Every point is kept within the slope (<see cref="OmsiTerrainShapeSettings.SlopeRatio"/>)
        /// from every lowered point, up to <see cref="OmsiTerrainShapeSettings.MaximumReachMeters"/> away: this only lowers, so no cap is
        /// broken and no point rises over its height before (ADR 107). Points under a road or an object keep their height: a lifted junction
        /// stands on its column, not on the slope from the ramp below it. <paramref name="before"/> holds the heights before the caps.
        /// </summary>
        private static void KeepSlopeFromCappedPoints(float[] heights, float[] before, bool[] underRoad, double step, OmsiTerrainShapeSettings settings)
        {
            var size = OmsiTerrain.Resolution;
            var cells = (int)Math.Ceiling(settings.MaximumReachMeters / step);
            var sources = new List<int>();
            var levels = new List<float>();
            for (var index = 0; index < heights.Length; index++)
                if (heights[index] < before[index] - 1e-4f)
                {
                    sources.Add(index);
                    levels.Add(heights[index]);
                }
            for (var at = 0; at < sources.Count; at++)
            {
                int row = sources[at] / size, column = sources[at] % size;
                double level = levels[at];
                for (var r = Math.Max(0, row - cells); r <= Math.Min(size - 1, row + cells); r++)
                    for (var c = Math.Max(0, column - cells); c <= Math.Min(size - 1, column + cells); c++)
                    {
                        var index = r * size + c;
                        if (underRoad[index])
                            continue;
                        var distance = step * Math.Sqrt((r - row) * (r - row) + (c - column) * (c - column));
                        if (distance > settings.MaximumReachMeters)
                            continue;
                        var limit = level + distance / settings.SlopeRatio;
                        if (heights[index] > limit)
                            heights[index] = (float)limit;
                    }
            }
        }

        /// <summary>
        /// The height of a grid point beside roads: the ground, kept within the slope from every shoulder. Where the slopes
        /// of roads at different heights leave no height in common, such as between the arms of a hairpin on a hill, the
        /// terrain runs straight from kerb to kerb, weighted by the distance to each, so it meets every kerb; flat shoulders
        /// would leave a step at both, and letting the last road win a wall at the kerb of the others.
        /// </summary>
        private static double Beside(List<Place> near, double ground, double shoulder, OmsiTerrainShapeSettings settings)
        {
            double lowest = double.MinValue, highest = double.MaxValue;
            foreach (var place in near)
            {
                var level = place.EdgeHeight - settings.BelowEdgeMeters;
                var spread = Math.Max(0.0, place.Outside - shoulder) / settings.SlopeRatio;
                lowest = Math.Max(lowest, level - spread);
                highest = Math.Min(highest, level + spread);
            }
            if (lowest <= highest)
                return Math.Max(lowest, Math.Min(highest, ground));
            double sum = 0.0, weights = 0.0;
            foreach (var place in near)
            {
                var weight = 1.0 / Math.Max(0.01, place.Outside);
                sum += (place.EdgeHeight - settings.BelowEdgeMeters) * weight;
                weights += weight;
            }
            return sum / weights;
        }

        /// <summary>Where a grid point lies relative to one road.</summary>
        private sealed class Place
        {
            /// <summary>Metres outside the road's edge; zero or less under the road.</summary>
            public double Outside;

            public double RoadHeight;
            public double EdgeHeight;

            /// <summary>
            /// True within <c>shoulder</c> of a road end on a connection point of an object, and under a junction object:
            /// the terrain beneath lies below the carriageway rather than the kerbs.
            /// </summary>
            public bool NearObject;

            /// <summary>How far below <see cref="RoadHeight"/> the ground lies under the road.</summary>
            public double Below;
        }

        private static bool Locate(OmsiShapedRoad road, double x, double y, double shoulder, OmsiTerrainShapeSettings settings, out Place place)
        {
            place = null;
            if (!Nearest(road, x, y, out var along, out var lateral, out var beyondEnd))
                return false;
            var atStart = along < road.Spline.LengthMeters / 2.0;
            var atObject = atStart ? road.StartsAtObject : road.EndsAtObject;
            if (beyondEnd && atObject)
                return false;
            var roadHeight = road.Spline.HeightAt(along);
            // The cant tilts the cross-section: the height at a place across the road is the centre's less cant × the place's offset, within the
            // half cant width (openOMSI, offset_point); outside the road the terrain starts from the height of the edge.
            if (!beyondEnd)
                roadHeight = road.Spline.SurfaceHeightAt(along, Math.Max(road.Left, Math.Min(road.Right, lateral)), road.HalfCantWidth);
            // Past the ends the road edge is the end itself, so the slopes round off around it.
            var edge = beyondEnd ? 0.0 : lateral >= 0 ? road.Right : -road.Left;
            var outside = Math.Abs(lateral) - edge;
            if (outside > settings.MaximumReachMeters)
                return false;
            var fromEnd = atStart ? along : road.Spline.LengthMeters - along;
            // An open end has no face down to kerb-high ground: the terrain there meets the carriageway instead, under the road
            // near the end and from the end on, so no gap opens between the end of the road surface and the ground.
            var open = !atObject && (atStart ? road.Spline.PreviousId : road.Spline.NextId) == 0;
            // Under the road the ground lies below the lowest part of the cross-section there, such as the carriageway rather than the kerbs;
            // near an object or an open end below the lowest part of all. openOMSI fits the ground to the road and does not cut it away (ADR 107).
            var nearObject = (atObject || open) && fromEnd <= shoulder;
            place = new Place
            {
                Outside = outside, RoadHeight = roadHeight + (nearObject ? road.LowestHeight : road.LowestAt(lateral)),
                EdgeHeight = roadHeight + (open && beyondEnd ? 0.0 : road.EdgeHeight), NearObject = nearObject, Below = settings.BelowSurfaceMeters
            };
            return true;
        }

        /// <summary>
        /// The nearest point of the centre line: the distance along the spline, the signed distance to its right, and
        /// whether the nearest point is an end with the position beyond it.
        /// </summary>
        private static bool Nearest(OmsiShapedRoad road, double x, double y, out double along, out double lateral, out bool beyondEnd)
        {
            along = 0.0;
            lateral = 0.0;
            beyondEnd = false;
            var best = double.MaxValue;
            var points = road.Points;
            var segmentLength = road.Spline.LengthMeters / (points.Length - 1);
            for (var index = 0; index + 1 < points.Length; index++)
            {
                var ax = points[index].X;
                var ay = points[index].Y;
                var dx = points[index + 1].X - ax;
                var dy = points[index + 1].Y - ay;
                var lengthSquared = dx * dx + dy * dy;
                var t = lengthSquared < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - ax) * dx + (y - ay) * dy) / lengthSquared));
                var px = ax + dx * t;
                var py = ay + dy * t;
                var distance = (x - px) * (x - px) + (y - py) * (y - py);
                if (distance >= best)
                    continue;
                best = distance;
                along = (index + t) * segmentLength;
                // Right of the travel direction is positive.
                var length = Math.Sqrt(lengthSquared);
                var side = length < 1e-9 ? 0.0 : ((x - ax) * dy - (y - ay) * dx) / length;
                lateral = (side < 0.0 ? -1.0 : 1.0) * Math.Sqrt(distance);
                beyondEnd = index == 0 && t <= 0.0 && ((x - ax) * dx + (y - ay) * dy) < 0.0 ||
                            index + 2 == points.Length && t >= 1.0 && ((x - points[index + 1].X) * dx + (y - points[index + 1].Y) * dy) > 0.0;
            }
            return best < double.MaxValue;
        }
    }
}
