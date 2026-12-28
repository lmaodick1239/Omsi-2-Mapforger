using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>Read-only overview of an OMSI map and its referenced map tiles.</summary>
    public sealed class OmsiMapSummary
    {
        /// <summary>Tile edge of classic maps without [worldcoordinates].</summary>
        public const double ClassicTileSizeMeters = 300.0;

        public string Name { get; internal set; }
        public string FriendlyName { get; internal set; }
        public string Description { get; internal set; }
        public string RootPath { get; internal set; }
        public string GlobalConfigPath { get; internal set; }
        public List<OmsiTileSummary> Tiles { get; } = new List<OmsiTileSummary>();
        public List<string> Warnings { get; } = new List<string>();
        /// <summary>
        /// The edge of the tiles in metres: 300 for classic maps; for [worldcoordinates] maps the edge of their middle row
        /// of Web Mercator tiles (<see cref="OmsiWorldTiles.GridEdgeMeters"/>), about 371.9 m for Berlin-Spandau.
        /// </summary>
        public double TileSizeMeters { get; internal set; } = ClassicTileSizeMeters;

        /// <summary>True when global.cfg contains [worldcoordinates]: the tiles are Web Mercator tiles (<see cref="OmsiWorldTiles"/>).</summary>
        public bool UsesWorldCoordinates { get; internal set; }

        /// <summary>The [NextIDCode] value of global.cfg, or null when it is missing.</summary>
        public int? NextIdCode { get; internal set; }

        /// <summary>Highest object, attachment or spline ID in the base tiles; chrono tiles are not read here.</summary>
        public int HighestBaseTileId { get; internal set; }

        public int ObjectCount { get; internal set; }
        public int SplineCount { get; internal set; }
        public int AttachmentCount { get; internal set; }
        public int TerrainTileCount { get; internal set; }
    }

    /// <summary>Counts recognizable records in one OMSI map tile.</summary>
    public sealed class OmsiTileSummary
    {
        public int X { get; internal set; }
        public int Y { get; internal set; }
        public string FileName { get; internal set; }
        public int ObjectCount { get; internal set; }
        public int SplineCount { get; internal set; }
        public int AttachmentCount { get; internal set; }
        public bool IsAvailable { get; internal set; }
        public List<OmsiObjectRecord> Objects { get; } = new List<OmsiObjectRecord>();
        public List<OmsiSplineRecord> Splines { get; } = new List<OmsiSplineRecord>();

        /// <summary>[attachObj] records: objects hanging at an attachment point of an earlier object of this tile.</summary>
        public List<OmsiAttachedObjectRecord> AttachedObjects { get; } = new List<OmsiAttachedObjectRecord>();

        /// <summary>[splineAttachement] records and their repeaters, in file order.</summary>
        public List<OmsiSplineAttachmentRecord> SplineAttachments { get; } = new List<OmsiSplineAttachmentRecord>();
        public float TerrainMinHeight { get; internal set; }
        public float TerrainMaxHeight { get; internal set; }
        public bool HasTerrain { get; internal set; }

        /// <summary>
        /// The tile's water ([water] and tile.map.water): the surface's height at the corners (0, 0), (edge, 0), (0, edge)
        /// and (edge, edge); null without [water]. As in Omsi.exe, a missing or odd .water file puts all four at −5 m.
        /// </summary>
        public float[] Water { get; internal set; }
    }

    /// <summary>Placement values needed for a top-down map overview.</summary>
    public sealed class OmsiObjectRecord
    {
        public string AssetPath { get; internal set; }
        public int Id { get; internal set; }
        public double LocalX { get; internal set; }
        public double LocalY { get; internal set; }
        public double Height { get; internal set; }
        public double HeadingDegrees { get; internal set; }

        /// <summary>
        /// Tilt about the object's right axis; positive lowers its front. OMSI turns an object by bank, then pitch, then
        /// heading, like Direct3D's yaw-pitch-roll.
        /// </summary>
        public double PitchDegrees { get; internal set; }

        /// <summary>Tilt about the object's forward axis; positive raises its right side.</summary>
        public double BankDegrees { get; internal set; }

        /// <summary>The [rule] and [kill_rule] records after it in its tile, for its [path]s.</summary>
        public List<OmsiPathRule> Rules { get; } = new List<OmsiPathRule>();

        /// <summary>
        /// The object's labels, which fill its string variables in order (sign texts, line numbers, a tree's texture and
        /// size, the seven lines of a bus stop). Empty labels are kept; none when the object has none.
        /// </summary>
        public IReadOnlyList<string> Labels { get; internal set; } = OmsiLabels.None;

        /// <summary>
        /// The ID of the [varparent] after the object: the element whose data it shows or runs, such as the crossing a traffic
        /// light belongs to or the bus stop a departure display lists (ADR 082); null when it has none.
        /// </summary>
        public int? VarParentId { get; internal set; }
    }

    /// <summary>The label list shared by every element without labels, so the many objects that have none cost nothing.</summary>
    internal static class OmsiLabels
    {
        public static readonly string[] None = new string[0];
    }

    /// <summary>
    /// A [rule] for one path of the object or spline before it in the tile, such as <c>0 priority 192 0</c>: who goes
    /// first at a junction, a speed limit, how much traffic uses the path, or which vehicles may. [kill_rule] takes away a
    /// rule the element brings, as a chrono variant does.
    /// </summary>
    public sealed class OmsiPathRule
    {
        internal OmsiPathRule()
        {
        }

        /// <summary>A rule to write, such as <c>new OmsiPathRule(2, "speedlimit", 30)</c>.</summary>
        public OmsiPathRule(int pathIndex, string name, double value, double extra = 0.0)
        {
            PathIndex = pathIndex;
            Name = name;
            Value = value;
            Extra = extra;
        }

        /// <summary>The path of the element, from 0.</summary>
        public int PathIndex { get; internal set; }

        /// <summary>Such as priority, speedlimit, trafficdensity, trucks, no_cars or bus.</summary>
        public string Name { get; internal set; }

        public double Value { get; internal set; }

        /// <summary>The last field: for trafficdensity the traffic group.</summary>
        public double Extra { get; internal set; }

        public bool Kills { get; internal set; }
    }

    /// <summary>An object attached to an attachment point ([new_attachment]) of its parent object.</summary>
    public sealed class OmsiAttachedObjectRecord
    {
        public string AssetPath { get; internal set; }
        public int Id { get; internal set; }

        /// <summary>The parent's ID; the parent is written earlier in the same tile.</summary>
        public int ParentId { get; internal set; }

        /// <summary>Index of the parent's [new_attachment] point.</summary>
        public int AttachPointIndex { get; internal set; }

        public double HeadingDegrees { get; internal set; }

        /// <summary>Pitch and bank as for <see cref="OmsiObjectRecord"/>, relative to the attachment point.</summary>
        public double PitchDegrees { get; internal set; }

        public double BankDegrees { get; internal set; }

        /// <summary>The labels as for <see cref="OmsiObjectRecord.Labels"/>, such as the line number on a bus stop's plate.</summary>
        public IReadOnlyList<string> Labels { get; internal set; } = OmsiLabels.None;

        /// <summary>The [varparent] after the attached object, as for <see cref="OmsiObjectRecord.VarParentId"/>; most traffic light heads hang this way.</summary>
        public int? VarParentId { get; internal set; }
    }

    /// <summary>A row of objects along a spline chain: lamps, posts, signs or a single bus stop.</summary>
    public sealed class OmsiSplineAttachmentRecord
    {
        public string AssetPath { get; internal set; }
        public int Id { get; internal set; }

        /// <summary>The spline in this tile's spline order, [spline] and [spline_h] counted together.</summary>
        public int SplineIndex { get; internal set; }

        /// <summary>Distance to the right of the spline.</summary>
        public double LateralOffset { get; internal set; }

        /// <summary>Height above the spline.</summary>
        public double Height { get; internal set; }

        /// <summary>Distance of the first object from the start of the spline.</summary>
        public double StartDistance { get; internal set; }

        /// <summary>Heading relative to the spline's direction.</summary>
        public double HeadingDegrees { get; internal set; }

        /// <summary>Distance between objects; 0 places one object.</summary>
        public double Interval { get; internal set; }

        /// <summary>Objects follow while their distance from the first does not exceed this.</summary>
        public double Range { get; internal set; }

        /// <summary>True for [splineAttachement_repeater], which continues a row on another tile.</summary>
        public bool IsRepeater { get; internal set; }

        /// <summary>
        /// The tilt flag: the objects lie in the road's surface, tilted by its gradient and, within the width the cant acts over, its
        /// cant, instead of standing upright (openOMSI, <c>place_upto</c> in map_index.rs).
        /// </summary>
        public bool Tilt { get; internal set; }
    }

    /// <summary>Plan-view curve parameters for one map spline.</summary>
    public sealed class OmsiSplineRecord
    {
        public string AssetPath { get; internal set; }
        public int Id { get; internal set; }

        /// <summary>ID of the spline connected to this spline's start, or 0 when the start is open.</summary>
        public int PreviousId { get; internal set; }

        /// <summary>ID of the spline connected to this spline's end, or 0 when the end is open.</summary>
        public int NextId { get; internal set; }
        public double LocalX { get; internal set; }
        public double LocalY { get; internal set; }
        public double Height { get; internal set; }

        /// <summary>Absolute height at the end: the start height plus the height difference of the record.</summary>
        public double EndHeight { get; internal set; }

        /// <summary>Gradient in percent at the start and the end; it changes evenly in between (fields 11 and 12).</summary>
        public double GradientStartPercent { get; internal set; }

        public double GradientEndPercent { get; internal set; }

        /// <summary>
        /// Cant at the start and the end in percent: how much the cross-section rises or falls per metre across the road, positive
        /// lowering the right side, changing evenly along the spline (fields 13 and 14).
        /// </summary>
        public double CantStartPercent { get; internal set; }

        public double CantEndPercent { get; internal set; }

        /// <summary>
        /// Skew at the start and the end (tile version 14 on, else null): a cross-section at a metre out from the centre is shifted along the
        /// spline by that many metres times the skew, so two splines meeting at a corner can mitre there.
        /// </summary>
        public double? SkewStart { get; internal set; }

        public double? SkewEnd { get; internal set; }

        /// <summary>The half cant width of a spline without a profile (OMSI: 10 m; openOMSI DEFAULT_HALF_CANT_WIDTH).</summary>
        public const double DefaultHalfCantWidth = 10.0;

        /// <summary>
        /// The height of the centre line after <paramref name="distance"/> metres, as openOMSI draws it (SplineCurve::height_at in
        /// crates/omsi-geometry): a plain [spline] climbs with its gradient changing evenly from start to end; a [spline_h] runs as the
        /// cubic that leaves with the start gradient, arrives with the end gradient and climbs exactly to <see cref="EndHeight"/>.
        /// The share along the spline is clamped to its ends as in openOMSI.
        /// </summary>
        public double HeightAt(double distance)
        {
            var length = Math.Max(LengthMeters, 1e-6);
            var share = Math.Max(0.0, Math.Min(1.0, distance / length));
            if (IsSplineH)
            {
                double start = GradientStartPercent / 100.0 * length, end = GradientEndPercent / 100.0 * length;
                double square = share * share, cube = square * share;
                return Height + (cube - 2.0 * square + share) * start + (3.0 * square - 2.0 * cube) * (EndHeight - Height) + (cube - square) * end;
            }
            var gradient = GradientStartPercent + (GradientEndPercent - GradientStartPercent) * share * 0.5;
            return Height + distance * gradient / 100.0;
        }

        /// <summary>The gradient in percent after <paramref name="distance"/> metres, the slope of <see cref="HeightAt"/> (openOMSI slope_at).</summary>
        public double GradientAtPercent(double distance)
        {
            var length = Math.Max(LengthMeters, 1e-6);
            var share = Math.Max(0.0, Math.Min(1.0, distance / length));
            if (IsSplineH)
            {
                double start = GradientStartPercent / 100.0 * length, end = GradientEndPercent / 100.0 * length;
                return ((3.0 * share * share - 4.0 * share + 1.0) * start + (6.0 * share - 6.0 * share * share) * (EndHeight - Height)
                    + (3.0 * share * share - 2.0 * share) * end) / length * 100.0;
            }
            return GradientStartPercent + (GradientEndPercent - GradientStartPercent) * share;
        }

        /// <summary>The cant in percent after <paramref name="distance"/> metres, changing evenly from start to end (openOMSI cant_at).</summary>
        public double CantAtPercent(double distance)
        {
            var length = Math.Max(LengthMeters, 1e-6);
            var share = Math.Max(0.0, Math.Min(1.0, distance / length));
            return CantStartPercent + (CantEndPercent - CantStartPercent) * share;
        }

        /// <summary>
        /// The height of the road surface after <paramref name="distance"/> metres and <paramref name="across"/> metres to the right of
        /// the centre line (before any profile height): the centre's height less the cant times the offset, the offset clamped to the half
        /// cant width (openOMSI SplineCurve::offset_point). Every part that draws, cuts or shapes along a spline uses this one height.
        /// </summary>
        public double SurfaceHeightAt(double distance, double across, double halfCantWidth)
        {
            var width = Math.Max(0.0, halfCantWidth);
            return HeightAt(distance) - Math.Max(-width, Math.Min(width, across)) * CantAtPercent(distance) / 100.0;
        }

        public double HeadingDegrees { get; internal set; }
        public double LengthMeters { get; internal set; }

        /// <summary>Constant curve radius; 0 is straight and a positive radius turns right (clockwise in plan view).</summary>
        public double RadiusMeters { get; internal set; }

        /// <summary>
        /// True when the record comes from a [spline_h] section. It shares the leading fields of [spline] and inserts
        /// the height difference between start and end as field 13; cant, skew and chain offset move back by one.
        /// </summary>
        public bool IsSplineH { get; internal set; }

        /// <summary>True when the record ends with "mirror": the cross-section is turned over.</summary>
        public bool IsMirrored { get; internal set; }

        /// <summary>The [rule] and [kill_rule] records after it in its tile, for the paths of its profile.</summary>
        public List<OmsiPathRule> Rules { get; } = new List<OmsiPathRule>();

        /// <summary>
        /// The record's last number (tile version 11 on): how far along its chain the spline begins, as OMSI's editor
        /// writes it. Rows along the spline count their start distance from it, and the textures run on across the chain's
        /// joints with it (openOMSI, `crates/omsi-world/src/map_index.rs`); null when the record has none.
        /// </summary>
        public double? ChainOffset { get; internal set; }

        /// <summary>
        /// Set on a section cut from a longer spline (never read from or written to a tile): the length of the whole spline and the
        /// section's start along it, so a scale-by-length texture keeps the whole spline's v instead of stretching over the section.
        /// </summary>
        internal double? ScaleLengthMeters { get; set; }

        internal double ScaleStartMeters { get; set; }

        /// <summary>A copy of the record that does not change when the map is read anew, such as for planning on the spline as it was.</summary>
        internal OmsiSplineRecord Clone()
        {
            return (OmsiSplineRecord)MemberwiseClone();
        }

        /// <summary>
        /// The share of the whole spline a scale-by-length texture has reached after <paramref name="distance"/> metres of this record:
        /// distance over length, or for a section (<see cref="ScaleLengthMeters"/>) its start plus distance over the whole spline's length.
        /// </summary>
        internal double LengthShare(double distance)
        {
            if (ScaleLengthMeters.HasValue)
                return (ScaleStartMeters + distance) / Math.Max(ScaleLengthMeters.Value, 1e-6);
            return distance / Math.Max(LengthMeters, 1e-6);
        }

        /// <summary>
        /// True when [spline_terrain_align] or [spline_terrain_align_2] follows the spline: the terrain was fitted to it, as
        /// OMSI's editor marks such roads, and OMSI cuts the terrain away under it and closes the cut up to the road edge
        /// (seen in OMSI by the user on 24 October 2026).
        /// </summary>
        public bool AlignsTerrain { get; internal set; }
    }
}
