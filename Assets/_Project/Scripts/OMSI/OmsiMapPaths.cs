using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// One path the AI drives or walks: a lane of a spline after the [path]s of its profile, or a [path] of an object such
    /// as a junction. Its points run in the path's own order; <see cref="Direction"/> says which way it is used.
    /// </summary>
    public sealed class OmsiMapPath
    {
        public int TileX { get; internal set; }
        public int TileY { get; internal set; }

        /// <summary>The ID of the spline or object it belongs to.</summary>
        public int ElementId { get; internal set; }

        public bool OnSpline { get; internal set; }

        /// <summary>True for a path of an object with [switch]: its element is the switch that sets which branch trains take (ADR 105, M5).</summary>
        public bool OnSwitch { get; internal set; }

        /// <summary>The switch position in which trains take this path ([switchdir] of the .sco), or null for a path without one.</summary>
        public int? SwitchPosition { get; internal set; }

        /// <summary>Its place among the [path]s of the profile or object, as [rule]s name it.</summary>
        public int PathIndex { get; internal set; }

        /// <summary>0 for roads, 1 for pedestrians, 2 for rails.</summary>
        public int Kind { get; internal set; }

        /// <summary>0 from its first point to its last, 1 the other way, 2 both ways; a mirrored spline's are turned round already.</summary>
        public int Direction { get; internal set; }

        /// <summary>The indicator a vehicle sets on it: 0 none, 2 left, 3 right.</summary>
        public int Blinker { get; internal set; }

        public double Width { get; internal set; }

        /// <summary>The path's length as OMSI counts it: the length of the spline for a spline's lane, the one in the .sco for an object's path.</summary>
        public double LengthMeters { get; internal set; }

        /// <summary>The path in world metres.</summary>
        public OmsiMapPoint[] Points { get; internal set; }

        /// <summary>Optional elevation in world metres for each point in <see cref="Points"/>, or null to sample terrain.</summary>
        public double[] SampleHeights { get; internal set; }

        /// <summary>Absolute height at the first point: a spline's road surface there plus the lane's profile height, an object's height plus the path's.</summary>
        public double StartHeight { get; internal set; }

        /// <summary>Absolute height at the last point.</summary>
        public double EndHeight { get; internal set; }

        /// <summary>The rules of its element for this path, in the order of the tile.</summary>
        public List<OmsiPathRule> Rules { get; } = new List<OmsiPathRule>();

        /// <summary>True when no other path of its kind joins its first point, as traffic would need to go on or come in there.</summary>
        public bool OpenStart { get; internal set; }

        /// <summary>True when no other path of its kind joins its last point.</summary>
        public bool OpenEnd { get; internal set; }

        /// <summary>The value of the last rule of a name for this path that is not taken away, or null.</summary>
        public double? Rule(string name)
        {
            double? value = null;
            foreach (var rule in Rules)
                if (string.Equals(rule.Name, name, StringComparison.OrdinalIgnoreCase))
                    value = rule.Kills ? (double?)null : rule.Value;
            return value;
        }
    }

    /// <summary>
    /// The AI paths of a map, as openOMSI builds its lanes: every [path] of a spline's profile beside the spline, every
    /// [path] of an object turned with it, and the rules after each element. Paths join where one ends within
    /// <see cref="LinkMeters"/> of where another of its kind starts, heading the same way within <see cref="LinkDegrees"/> and less than
    /// <see cref="LinkHeightMeters"/> above or below it (openOMSI Network::can_link).
    /// </summary>
    public static class OmsiMapPaths
    {
        public const double LinkMeters = 1.5;
        public const double LinkDegrees = 40.0;

        /// <summary>Ends this far apart in height or more do not join, such as a road on a bridge and one below (openOMSI Network::can_link).</summary>
        public const double LinkHeightMeters = 3.0;

        /// <summary>
        /// Pedestrian path ends this far apart in height or more meet at no common junction: openOMSI's pavement network takes an end into a
        /// junction less than 1.2 m away in plan and less than 2.5 m above or below (people/pednet.rs, PedNet::node_of).
        /// </summary>
        public const double PedestrianLinkHeightMeters = 2.5;

        /// <summary>True when two vehicle or rail ends lie close enough in height to join.</summary>
        public static bool HeightsJoin(double first, double second)
        {
            return Math.Abs(first - second) < LinkHeightMeters;
        }

        /// <summary>True when two ends of paths of <paramref name="kind"/> lie close enough in height to join (pedestrian paths: 2.5 m).</summary>
        public static bool HeightsJoin(int kind, double first, double second)
        {
            return Math.Abs(first - second) < (kind == 1 ? PedestrianLinkHeightMeters : LinkHeightMeters);
        }

        /// <summary>The paths of a tile's splines and objects; elements whose file the installation lacks have none.</summary>
        /// <param name="sceneryObjects">The .sco of an asset path, or null when there is none.</param>
        /// <param name="splineProfiles">The .sli of an asset path, or null when there is none.</param>
        public static List<OmsiMapPath> OfTile(OmsiMapSummary summary, OmsiTileSummary tile, Func<string, OmsiSceneryObject> sceneryObjects,
            Func<string, OmsiSplineProfile> splineProfiles)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            var paths = new List<OmsiMapPath>();
            foreach (var spline in tile.Splines)
            {
                var profile = splineProfiles?.Invoke(spline.AssetPath);
                if (profile == null || !(spline.LengthMeters > 0.0) || double.IsInfinity(spline.LengthMeters))
                    continue;
                for (var index = 0; index < profile.Lanes.Count; index++)
                {
                    var lane = profile.Lanes[index];
                    if (lane.Kind == OmsiSplineProfile.UnreadableLane)
                        continue;
                    // A mirrored spline's lanes lie on the other side and run the other way, as its carriageway does.
                    var direction = spline.IsMirrored && lane.Direction != 2 ? 1 - lane.Direction : lane.Direction;
                    var offset = lane.X * (spline.IsMirrored ? -1.0 : 1.0);
                    var halfCant = profile.HalfCantWidth ?? OmsiSplineRecord.DefaultHalfCantWidth;
                    var path = new OmsiMapPath
                    {
                        TileX = tile.X, TileY = tile.Y, ElementId = spline.Id, OnSpline = true, PathIndex = index, Kind = lane.Kind, Direction = direction,
                        Width = lane.Width, LengthMeters = spline.LengthMeters, Points = SplineLane(tile, spline, offset, summary.TileSizeMeters),
                        SampleHeights = SplineLaneHeights(spline, lane.Height),
                        StartHeight = spline.SurfaceHeightAt(0.0, offset, halfCant) + lane.Height,
                        EndHeight = spline.SurfaceHeightAt(spline.LengthMeters, offset, halfCant) + lane.Height
                    };
                    path.Rules.AddRange(spline.Rules.FindAll(rule => rule.PathIndex == index));
                    paths.Add(path);
                }
            }
            foreach (var record in tile.Objects)
            {
                var sceneryObject = sceneryObjects?.Invoke(record.AssetPath);
                if (sceneryObject == null)
                    continue;
                for (var index = 0; index < sceneryObject.Paths.Count; index++)
                {
                    var objectPath = sceneryObject.Paths[index];
                    if (!(objectPath.LengthMeters > 0.0) || double.IsInfinity(objectPath.LengthMeters))
                        continue;
                    var path = new OmsiMapPath
                    {
                        TileX = tile.X, TileY = tile.Y, ElementId = record.Id, PathIndex = index, Kind = objectPath.Kind, Direction = objectPath.Direction,
                        Blinker = objectPath.Blinker, Width = objectPath.WidthMeters, LengthMeters = objectPath.LengthMeters, Points = ObjectLane(tile, record, objectPath, summary.TileSizeMeters),
                        OnSwitch = sceneryObject.IsSwitch, SwitchPosition = objectPath.SwitchPosition,
                        // An object with paths stands at its absolute height (openOMSI SceneryObject::absolute_height); only its heading turns the paths.
                        StartHeight = record.Height + objectPath.Height, EndHeight = record.Height + objectPath.EndHeight
                    };
                    path.Rules.AddRange(record.Rules.FindAll(rule => rule.PathIndex == index));
                    paths.Add(path);
                }
            }
            return paths;
        }

        /// <summary>
        /// Marks the ends of paths no other path joins, as openOMSI would leave its lanes unlinked there: traffic leaving a
        /// path finds no path starting within reach and heading its way, or traffic coming in finds none ending there.
        /// </summary>
        /// <param name="paths">All paths around those to check, such as of their tiles and the neighbours.</param>
        public static void FindOpenEnds(IList<OmsiMapPath> paths)
        {
            if (paths == null)
                throw new ArgumentNullException(nameof(paths));
            // The ends of every path in each way it is used, in a grid of cells as large as the reach.
            var starts = new Dictionary<long, List<End>>();
            var finishes = new Dictionary<long, List<End>>();
            for (var index = 0; index < paths.Count; index++)
            {
                var path = paths[index];
                if (path.Points == null || path.Points.Length < 2)
                    continue;
                foreach (var forward in Ways(path.Direction))
                {
                    Add(starts, Entry(path, index, forward));
                    Add(finishes, Exit(path, index, forward));
                }
            }
            for (var index = 0; index < paths.Count; index++)
            {
                var path = paths[index];
                if (path.Points == null || path.Points.Length < 2)
                    continue;
                path.OpenStart = path.OpenEnd = false;
                foreach (var forward in Ways(path.Direction))
                {
                    // Leaving: another path must start here; coming in: another must end here.
                    var exit = Exit(path, index, forward);
                    var entry = Entry(path, index, forward);
                    var open = !Joined(starts, exit);
                    var unfed = !Joined(finishes, entry);
                    if (forward)
                    {
                        path.OpenEnd |= open;
                        path.OpenStart |= unfed;
                    }
                    else
                    {
                        path.OpenStart |= open;
                        path.OpenEnd |= unfed;
                    }
                }
            }
        }

        /// <summary>A lane beside a spline, <paramref name="offset"/> metres to its right, in world metres.</summary>
        public static OmsiMapPoint[] SplineLane(OmsiTileSummary tile, OmsiSplineRecord spline, double offset, double tileSize)
        {
            var count = SegmentCount(spline.LengthMeters);
            var points = new OmsiMapPoint[count + 1];
            for (var index = 0; index <= count; index++)
            {
                OmsiMapGeometry.GetLocalFrameAt(spline, spline.LengthMeters * index / count, out var position, out var heading);
                points[index] = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, position.X + Math.Cos(heading) * offset, position.Y - Math.Sin(heading) * offset,
                    tileSize);
            }
            return points;
        }

        /// <summary>The rendered elevation in world metres at each sample station of <see cref="SplineLane"/>.</summary>
        public static double[] SplineLaneHeights(OmsiSplineRecord spline, double laneHeight)
        {
            var count = SegmentCount(spline.LengthMeters);
            var heights = new double[count + 1];
            for (var index = 0; index <= count; index++)
                heights[index] = OmsiSplineSurface.BaseHeightAt(spline, spline.LengthMeters * index / count) + laneHeight;
            return heights;
        }

        /// <summary>A [path] of an object in world metres: in the object frame (x right, y forward) like a spline from its start, then turned with the object.</summary>
        public static OmsiMapPoint[] ObjectLane(OmsiTileSummary tile, OmsiObjectRecord record, OmsiObjectPath path, double tileSize)
        {
            var heading = record.HeadingDegrees * Math.PI / 180.0;
            var cos = Math.Cos(heading);
            var sin = Math.Sin(heading);
            var points = ObjectLaneLocal(path);
            for (var index = 0; index < points.Length; index++)
            {
                var local = points[index];
                points[index] = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, record.LocalX + local.X * cos + local.Y * sin, record.LocalY - local.X * sin + local.Y * cos,
                    tileSize);
            }
            return points;
        }

        /// <summary>A [path] of an object in the object frame (x right, y forward), unturned; the same points as <see cref="ObjectLane"/>.</summary>
        public static OmsiMapPoint[] ObjectLaneLocal(OmsiObjectPath path)
        {
            var lane = new OmsiSplineRecord
            {
                LocalX = path.X, LocalY = path.Y, HeadingDegrees = path.HeadingDegrees, LengthMeters = path.LengthMeters, RadiusMeters = path.RadiusMeters
            };
            var count = SegmentCount(path.LengthMeters);
            var points = new OmsiMapPoint[count + 1];
            for (var index = 0; index <= count; index++)
            {
                OmsiMapGeometry.GetLocalFrameAt(lane, path.LengthMeters * index / count, out var local, out _);
                points[index] = local;
            }
            return points;
        }

        /// <summary>A point every 4 m, at least 2 and at most 256 segments.</summary>
        private static int SegmentCount(double length)
        {
            return Math.Max(2, Math.Min(256, (int)Math.Ceiling(length / 4.0)));
        }

        /// <summary>Where a path is entered or left, one way round, with the heading of travel there in degrees.</summary>
        private struct End
        {
            public int Path;
            public int Kind;
            public double X;
            public double Y;
            public double Heading;
            public double Height;
        }

        private static IEnumerable<bool> Ways(int direction)
        {
            if (direction != 1)
                yield return true;
            if (direction != 0)
                yield return false;
        }

        private static End Entry(OmsiMapPath path, int index, bool forward)
        {
            var points = path.Points;
            return forward ? At(path, index, points[0], points[1], path.StartHeight) : At(path, index, points[points.Length - 1], points[points.Length - 2], path.EndHeight);
        }

        private static End Exit(OmsiMapPath path, int index, bool forward)
        {
            var points = path.Points;
            return forward ? At(path, index, points[points.Length - 1], points[points.Length - 2], path.EndHeight, true)
                : At(path, index, points[0], points[1], path.StartHeight, true);
        }

        /// <summary>The end at <paramref name="point"/>, heading away from <paramref name="next"/>, or towards it when <paramref name="leaving"/> is false.</summary>
        private static End At(OmsiMapPath path, int index, OmsiMapPoint point, OmsiMapPoint next, double height, bool leaving = false)
        {
            var dx = leaving ? point.X - next.X : next.X - point.X;
            var dy = leaving ? point.Y - next.Y : next.Y - point.Y;
            return new End { Path = index, Kind = path.Kind, X = point.X, Y = point.Y, Heading = Math.Atan2(dx, dy) * 180.0 / Math.PI, Height = height };
        }

        private static long Cell(double x, double y)
        {
            return ((long)Math.Floor(x / LinkMeters) << 32) ^ (uint)(int)Math.Floor(y / LinkMeters);
        }

        private static void Add(Dictionary<long, List<End>> grid, End end)
        {
            var cell = Cell(end.X, end.Y);
            if (!grid.TryGetValue(cell, out var list))
                grid[cell] = list = new List<End>();
            list.Add(end);
        }

        /// <summary>
        /// True when another path's end of the same kind lies within reach, less than <see cref="LinkHeightMeters"/> above or below, and heads the
        /// same way (pedestrian paths: within reach and less than <see cref="PedestrianLinkHeightMeters"/>, whatever their heading).
        /// </summary>
        private static bool Joined(Dictionary<long, List<End>> grid, End end)
        {
            var cellX = (long)Math.Floor(end.X / LinkMeters);
            var cellY = (long)Math.Floor(end.Y / LinkMeters);
            for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                {
                    if (!grid.TryGetValue(((cellX + dx) << 32) ^ (uint)(int)(cellY + dy), out var list))
                        continue;
                    foreach (var other in list)
                    {
                        if (other.Path == end.Path || other.Kind != end.Kind)
                            continue;
                        var distance = Math.Sqrt((other.X - end.X) * (other.X - end.X) + (other.Y - end.Y) * (other.Y - end.Y));
                        var turn = Math.Abs(OmsiRoadPlanner.Normalize(other.Heading - end.Heading));
                        // openOMSI joins the ends of pedestrian paths by place alone, whatever their heading, as pavement corners and
                        // crossings meet at an angle (people/pednet.rs); vehicles and trains need to go on the same way.
                        if (distance <= LinkMeters && HeightsJoin(end.Kind, other.Height, end.Height) && (end.Kind == 1 || turn < LinkDegrees))
                            return true;
                    }
                }
            return false;
        }
    }
}
