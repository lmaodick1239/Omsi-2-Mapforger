using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// The [splinehelper] connection points of placed objects (road pieces, junctions) that open spline ends lie on, in world metres. A
    /// spline joined to such a point has neighbour ID 0 (the object, not a spline, closes the road), so the editor's view must not
    /// close that end with its upright end face (<see cref="OmsiSplineSurface.Build(OmsiSplineRecord, OmsiSplineProfile, bool, bool, bool)"/>).
    /// Only objects near an open end are looked up, so a large map reads few .sco files.
    /// </summary>
    public sealed class OmsiConnectionPoints
    {
        /// <summary>A spline end this close to a connection point counts as lying on it.</summary>
        public const double MatchMeters = 0.05;

        /// <summary>Objects farther than this from every open end (beyond one cell around it) are not looked at.</summary>
        private const double ObjectCellMeters = 256.0;

        private readonly double tileSize;
        private readonly Dictionary<long, List<OmsiMapPoint>> cells = new Dictionary<long, List<OmsiMapPoint>>();

        private OmsiConnectionPoints(double tileSize)
        {
            this.tileSize = tileSize;
        }

        public int Count { get; private set; }

        /// <summary>
        /// Collects the connection points of the <paramref name="placements"/> that lie near an open end of <paramref name="tiles"/>
        /// (each tile with its splines). Returns null when nothing can be joined to an object.
        /// </summary>
        public static OmsiConnectionPoints Build(IEnumerable<OmsiHolePlacement> placements, IEnumerable<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>> tiles,
            OmsiJunctionCatalog catalog, double tileSize)
        {
            if (placements == null || tiles == null || catalog == null || !(tileSize > 0.0))
                return null;
            var near = new HashSet<long>();
            foreach (var pair in tiles)
            {
                var origin = OmsiMapGeometry.TileLocalToWorld(pair.Key.X, pair.Key.Y, 0.0, 0.0, tileSize);
                foreach (var spline in pair.Value)
                    foreach (var atEnd in new[] { false, true })
                    {
                        if ((atEnd ? spline.NextId : spline.PreviousId) != 0)
                            continue;
                        OmsiMapGeometry.GetLocalFrameAt(spline, atEnd ? spline.LengthMeters : 0.0, out var point, out _);
                        var cellX = (long)Math.Floor((origin.X + point.X) / ObjectCellMeters);
                        var cellY = (long)Math.Floor((origin.Y + point.Y) / ObjectCellMeters);
                        near.Add(Key(cellX, cellY));
                    }
            }
            if (near.Count == 0)
                return null;

            var result = new OmsiConnectionPoints(tileSize);
            // One lookup per path text in a case-sensitive dictionary: the catalog's own one compares without case, which costs much in Mono.
            var helpers = new Dictionary<string, IReadOnlyList<OmsiSplineHelper>>(StringComparer.Ordinal);
            foreach (var placement in placements)
            {
                if (placement.AssetPath == null)
                    continue;
                var origin = OmsiMapGeometry.TileLocalToWorld(placement.TileX, placement.TileY, placement.LocalX, placement.LocalY, tileSize);
                var cellX = (long)Math.Floor(origin.X / ObjectCellMeters);
                var cellY = (long)Math.Floor(origin.Y / ObjectCellMeters);
                if (!NearAny(near, cellX, cellY))
                    continue;
                if (!helpers.TryGetValue(placement.AssetPath, out var list))
                    helpers[placement.AssetPath] = list = catalog.Helpers(placement.AssetPath);
                foreach (var helper in list)
                {
                    OmsiTerrainHoleCatalog.Rotate(helper.X, helper.Height, helper.Y, placement.HeadingDegrees, placement.PitchDegrees, placement.BankDegrees,
                        out var east, out var north);
                    result.Add(origin.X + east, origin.Y + north);
                }
            }
            return result.Count == 0 ? null : result;
        }

        /// <summary>Whether a connection point lies within <see cref="MatchMeters"/> of a place given in tile-local metres.</summary>
        public bool Covers(int tileX, int tileY, double localX, double localY)
        {
            var world = OmsiMapGeometry.TileLocalToWorld(tileX, tileY, localX, localY, tileSize);
            var cellX = (long)Math.Floor(world.X);
            var cellY = (long)Math.Floor(world.Y);
            for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                    if (cells.TryGetValue(Key(cellX + dx, cellY + dy), out var points))
                        foreach (var point in points)
                            if ((point.X - world.X) * (point.X - world.X) + (point.Y - world.Y) * (point.Y - world.Y) <= MatchMeters * MatchMeters)
                                return true;
            return false;
        }

        private void Add(double x, double y)
        {
            var key = Key((long)Math.Floor(x), (long)Math.Floor(y));
            if (!cells.TryGetValue(key, out var points))
                cells.Add(key, points = new List<OmsiMapPoint>());
            points.Add(new OmsiMapPoint(x, y));
            Count++;
        }

        private static bool NearAny(HashSet<long> near, long cellX, long cellY)
        {
            for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                    if (near.Contains(Key(cellX + dx, cellY + dy)))
                        return true;
            return false;
        }

        private static long Key(long x, long y)
        {
            return (x << 32) ^ (y & 0xFFFFFFFFL);
        }
    }
}
