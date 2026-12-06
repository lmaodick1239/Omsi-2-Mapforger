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
            if (profile != null && profile.RightEdge - profile.LeftEdge > 0.0)
            {
                // A mirrored profile is turned over: its left edge lies on the right.
                Left = spline.IsMirrored ? -profile.RightEdge : profile.LeftEdge;
                Right = spline.IsMirrored ? -profile.LeftEdge : profile.RightEdge;
                EdgeHeight = profile.EdgeHeight;
                HalfCantWidth = profile.HalfCantWidth ?? Math.Max(-profile.LeftEdge, profile.RightEdge);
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

        public OmsiShapedJunction(OmsiTileSummary tile, OmsiObjectRecord item, IReadOnlyList<OmsiMapPoint[]> contours, double edgeHeight, double tileSizeMeters)
        {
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

        internal double OriginX => originX;
        internal double OriginY => originY;

        /// <summary>
        /// Metres outside the footprint, zero or less inside it, and the height of the object's plane at a world position.
        /// </summary>
        internal bool Locate(double x, double y, out double outside, out double planeHeight)
        {
            outside = 0.0;
            planeHeight = 0.0;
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
            return true;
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
    /// Fits the terrain heights of a tile to roads without touching anything else: under a road and on a shoulder beside it
    /// the terrain lies just below the height of the profile's edge, such as the top of a kerb, as OMSI's editor leaves it; OMSI
    /// cuts the terrain away under roads marked with [spline_terrain_align_2] and closes the cut up to the road edge, so
    /// ground lower than the edge would show there as a wall. Further out the terrain is kept within a slope from the
    /// shoulder, which cuts into higher ground and builds an embankment over lower ground, and beyond it stays as it was. A
    /// grid point under any road takes that road's height, so slopes of neighbouring pieces never lift or lower it; the
    /// result depends only on the base terrain and the roads. Where a road ends on a connection point of an object, such as a
    /// junction, the object goes on with the carriageway at the height of the spline: the terrain beyond that end stays as it
    /// is, and under the road within a grid diagonal of it the terrain lies below the spline, so no grid triangle reaching
    /// into the object rises above its carriageway. An open end, joined to nothing, is fitted the same way under the road
    /// and the slopes beyond it start at the carriageway, not the kerbs. A junction object joined by such a road is fitted like a road whose
    /// carriageway is the object's footprint: below it the terrain lies just under the object's plane, beside it on a
    /// shoulder at its kerbs, with slopes beyond.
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
            var changed = 0;
            var near = new List<Place>();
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
                        if (!junction.Locate(x, y, out var outside, out var planeHeight) || outside > settings.MaximumReachMeters)
                            continue;
                        near.Add(new Place { Outside = outside, RoadHeight = planeHeight, EdgeHeight = planeHeight + junction.EdgeHeight, NearObject = true });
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
                        height = (under.NearObject ? under.RoadHeight : under.EdgeHeight) - settings.BelowEdgeMeters;
                    else
                        height = Beside(near, height, shoulder, settings);
                    if (Math.Abs(height - heights[index]) > 1e-4)
                    {
                        heights[index] = (float)height;
                        changed++;
                    }
                }
            }
            return changed;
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
            {
                var spline = road.Spline;
                var cant = spline.CantStartPercent + (spline.CantEndPercent - spline.CantStartPercent) * (spline.LengthMeters > 0.0 ? along / spline.LengthMeters : 0.0);
                var across = Math.Max(road.Left, Math.Min(road.Right, lateral));
                roadHeight -= Math.Max(-road.HalfCantWidth, Math.Min(road.HalfCantWidth, across)) * cant / 100.0;
            }
            // Past the ends the road edge is the end itself, so the slopes round off around it.
            var edge = beyondEnd ? 0.0 : lateral >= 0 ? road.Right : -road.Left;
            var outside = Math.Abs(lateral) - edge;
            if (outside > settings.MaximumReachMeters)
                return false;
            var fromEnd = atStart ? along : road.Spline.LengthMeters - along;
            // An open end has no face down to kerb-high ground: the terrain there meets the carriageway instead, under the road
            // near the end and from the end on, so no gap opens between the end of the road surface and the ground.
            var open = !atObject && (atStart ? road.Spline.PreviousId : road.Spline.NextId) == 0;
            place = new Place
            {
                Outside = outside, RoadHeight = roadHeight, EdgeHeight = roadHeight + (open && beyondEnd ? 0.0 : road.EdgeHeight),
                NearObject = (atObject || open) && fromEnd <= shoulder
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
