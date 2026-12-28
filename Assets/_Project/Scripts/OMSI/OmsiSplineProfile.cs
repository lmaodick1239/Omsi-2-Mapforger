using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>A texture of a spline profile.</summary>
    public sealed class OmsiSplineTexture
    {
        /// <summary>Path relative to the OMSI installation: the <c>texture</c> folder next to the .sli file.</summary>
        public string Path { get; internal set; }

        /// <summary>True when [matl_alpha] follows the texture, so its alpha channel cuts or blends.</summary>
        public bool UsesAlpha { get; internal set; }

        /// <summary>True when [scaleTexByLength] follows the texture: its v runs from 0 to the point's scale over the whole spline, not per metre.</summary>
        public bool ScaleByLength { get; internal set; }

        /// <summary>The [patchwork_chain] that follows the texture, or null.</summary>
        public OmsiPatchworkChain Patchwork { get; internal set; }
    }

    /// <summary>How a spline without a surface seen from above is shown there.</summary>
    public enum OmsiSplineLineKind
    {
        /// <summary>The spline has a surface from above, or is a helper that only the OMSI editor shows.</summary>
        None,

        /// <summary>Wires above the ground, such as overhead lines, catenary and cross spans: narrow and at least 2.5 m up.</summary>
        Overhead,

        /// <summary>Narrow upright profiles from the ground, such as fences and walls.</summary>
        Fence
    }

    /// <summary>One point of a cross-section, left to right; x is positive to the right of the spline.</summary>
    public struct OmsiProfilePoint
    {
        public double X;
        public double Height;
        public double U;

        /// <summary>V grows by this much per metre along the spline; V is 0 at the spline start.</summary>
        public double VPerMeter;
    }

    /// <summary>A strip of the cross-section with one texture; extruded along the spline.</summary>
    public sealed class OmsiProfileStrip
    {
        public int TextureIndex { get; internal set; }
        public List<OmsiProfilePoint> Points { get; } = new List<OmsiProfilePoint>();
    }

    /// <summary>A lane of a spline type: [path] in the .sli, which vehicles and pedestrians follow.</summary>
    public sealed class OmsiSplineLane
    {
        /// <summary>0 for roads, 1 for pedestrians, 2 for rails; <see cref="OmsiSplineProfile.UnreadableLane"/> when unreadable.</summary>
        public int Kind { get; internal set; }

        /// <summary>Distance from the spline, positive to the right.</summary>
        public double X { get; internal set; }

        public double Height { get; internal set; }
        public double Width { get; internal set; }

        /// <summary>0 along the spline, 1 against it, 2 both ways.</summary>
        public int Direction { get; internal set; }
    }

    /// <summary>The graphical cross-section of a spline type (.sli): textures and the strips that use them.</summary>
    public sealed class OmsiSplineProfile
    {
        public List<OmsiSplineTexture> Textures { get; } = new List<OmsiSplineTexture>();
        public List<OmsiProfileStrip> Strips { get; } = new List<OmsiProfileStrip>();

        /// <summary>True for helper splines such as invisible paths, which only the OMSI editor shows.</summary>
        public bool EditorOnly { get; internal set; }

        /// <summary>
        /// For narrow splines that show little or nothing from above, whether they hang overhead like wires or stand on
        /// the ground like fences and walls; <see cref="OmsiSplineLineKind.None"/> for all others.
        /// </summary>
        public OmsiSplineLineKind LineKind { get; private set; }

        /// <summary>Strips at least this high everywhere count as overhead wires.</summary>
        public const double OverheadHeight = 2.5;

        /// <summary>
        /// [terrainholeprofile]: cross-sections that OMSI cuts out of the terrain along the spline, such as rail cuttings;
        /// the lateral positions of their [terrainholeprofilepnt] points, left to right.
        /// </summary>
        public List<List<double>> TerrainHoles { get; } = new List<List<double>>();

        /// <summary>The leftmost and rightmost point of the cross-section, metres from the spline; 0 when it has no strips.</summary>
        public double LeftEdge { get; private set; }

        public double RightEdge { get; private set; }

        /// <summary>The height of the cross-section at its outer edges, such as the top of a kerb, averaged over both sides.</summary>
        public double EdgeHeight { get; private set; }

        /// <summary>
        /// How far out from the centre line a spline's cant lifts the cross-section, as OMSI takes it (ADR 083): the [halfcantwidth] of the
        /// file, else as far as its [heightprofile]s reach either side, 0 for a type without them; beyond it the profile keeps the height it
        /// has there. Null when the profile was not read from a file.
        /// </summary>
        public double? HalfCantWidth { get; private set; }

        /// <summary>The kind of a lane whose [path] could not be read.</summary>
        public const int UnreadableLane = -1;

        /// <summary>The lanes in the order of the file; timetables name them by this index.</summary>
        public List<OmsiSplineLane> Lanes { get; } = new List<OmsiSplineLane>();

        /// <summary>The eight numbers of each [rail_enh] (enhanced rail: length of a single rail, track position, waves); kept as written.</summary>
        public List<double[]> RailEnhancements { get; } = new List<double[]>();

        /// <summary>The six numbers of each [third_rail]; kept as written.</summary>
        public List<double[]> ThirdRails { get; } = new List<double[]>();

        /// <summary>
        /// The cross-section turned over, as a spline with "mirror" or one running the other way shows it: left and right
        /// swap, and lanes along the spline run against it and the other way round.
        /// </summary>
        public OmsiSplineProfile Mirrored()
        {
            var result = new OmsiSplineProfile
            {
                EditorOnly = EditorOnly, LineKind = LineKind, LeftEdge = -RightEdge, RightEdge = -LeftEdge, EdgeHeight = EdgeHeight,
                HalfCantWidth = HalfCantWidth
            };
            result.Textures.AddRange(Textures);
            foreach (var strip in Strips)
            {
                var turned = new OmsiProfileStrip { TextureIndex = strip.TextureIndex };
                for (var index = strip.Points.Count - 1; index >= 0; index--)
                {
                    var point = strip.Points[index];
                    point.X = -point.X;
                    turned.Points.Add(point);
                }
                result.Strips.Add(turned);
            }
            foreach (var hole in TerrainHoles)
            {
                var turned = new List<double>();
                for (var index = hole.Count - 1; index >= 0; index--)
                    turned.Add(-hole[index]);
                result.TerrainHoles.Add(turned);
            }
            foreach (var lane in Lanes)
                result.Lanes.Add(new OmsiSplineLane
                {
                    Kind = lane.Kind, X = -lane.X, Height = lane.Height, Width = lane.Width,
                    Direction = lane.Direction == 0 ? 1 : lane.Direction == 1 ? 0 : lane.Direction
                });
            return result;
        }

        /// <summary>The cross-section with only the strips <paramref name="keep"/> takes, by their index; everything else as it is.</summary>
        internal OmsiSplineProfile WithStrips(Func<int, bool> keep)
        {
            var result = new OmsiSplineProfile
            {
                EditorOnly = EditorOnly, LineKind = LineKind, LeftEdge = LeftEdge, RightEdge = RightEdge, EdgeHeight = EdgeHeight, HalfCantWidth = HalfCantWidth
            };
            result.Textures.AddRange(Textures);
            for (var index = 0; index < Strips.Count; index++)
                if (keep(index))
                    result.Strips.Add(Strips[index]);
            result.TerrainHoles.AddRange(TerrainHoles);
            result.Lanes.AddRange(Lanes);
            return result;
        }

        /// <summary>
        /// The part of the cross-section between two distances right of the spline: strips cut at the bounds, upright
        /// strips within them, and the lanes whose middle lies within them.
        /// </summary>
        public OmsiSplineProfile Clipped(double from, double to)
        {
            var result = new OmsiSplineProfile { EditorOnly = EditorOnly, LineKind = LineKind, EdgeHeight = EdgeHeight, HalfCantWidth = HalfCantWidth };
            result.Textures.AddRange(Textures);
            double left = double.MaxValue, right = double.MinValue;
            foreach (var strip in Strips)
                for (var index = 0; index + 1 < strip.Points.Count; index++)
                {
                    var a = strip.Points[index];
                    var b = strip.Points[index + 1];
                    var low = Math.Min(a.X, b.X);
                    var high = Math.Max(a.X, b.X);
                    if (high < from - 1e-6 || low > to + 1e-6)
                        continue;
                    var piece = new OmsiProfileStrip { TextureIndex = strip.TextureIndex };
                    if (Math.Abs(b.X - a.X) < 1e-9)
                    {
                        // An upright strip, such as a kerb face, lies within the bounds whole.
                        piece.Points.Add(a);
                        piece.Points.Add(b);
                    }
                    else
                    {
                        piece.Points.Add(Cut(a, b, Math.Max(from, Math.Min(to, a.X))));
                        piece.Points.Add(Cut(a, b, Math.Max(from, Math.Min(to, b.X))));
                    }
                    result.Strips.Add(piece);
                    left = Math.Min(left, Math.Max(from, low));
                    right = Math.Max(right, Math.Min(to, high));
                }
            result.LeftEdge = left == double.MaxValue ? 0.0 : left;
            result.RightEdge = right == double.MinValue ? 0.0 : right;
            foreach (var lane in Lanes)
                if (lane.X >= from && lane.X <= to)
                    result.Lanes.Add(lane);
            return result;
        }

        /// <summary>The point of a profile segment at a distance right of the spline, its height and texture coordinates in proportion.</summary>
        private static OmsiProfilePoint Cut(OmsiProfilePoint a, OmsiProfilePoint b, double x)
        {
            if (Math.Abs(b.X - a.X) < 1e-9)
                return new OmsiProfilePoint { X = x, Height = a.Height, U = a.U, VPerMeter = a.VPerMeter };
            var share = (x - a.X) / (b.X - a.X);
            return new OmsiProfilePoint
            {
                X = x, Height = a.Height + (b.Height - a.Height) * share, U = a.U + (b.U - a.U) * share, VPerMeter = a.VPerMeter + (b.VPerMeter - a.VPerMeter) * share
            };
        }

        /// <summary>
        /// Reads a .sli file. Texture names are resolved against the <c>texture</c> folder next to
        /// <paramref name="assetPath"/>, the path the tile files use.
        /// </summary>
        public static OmsiSplineProfile Parse(byte[] bytes, string assetPath)
        {
            var file = OmsiRecordFile.Parse(bytes, null);
            var path = (assetPath ?? string.Empty).Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var folder = Path.GetDirectoryName(path) ?? string.Empty;
            var result = new OmsiSplineProfile();
            OmsiProfileStrip strip = null;
            double? explicitCantWidth = null;
            double heightLow = 0.0, heightHigh = 0.0;
            foreach (var record in file.Records)
            {
                // A keyword stands at the start of its line; an indented "[path]" in a commented explanation is no keyword (as openOMSI reads
                // profiles, and as the timetables of Berlin-Spandau number the lanes, ADR 093).
                if (record.Header.Text.Length > 0 && char.IsWhiteSpace(record.Header.Text[0]))
                    continue;
                // Keywords are followed by their values; comments come after them and are ignored.
                var values = record.AllValues();
                switch (record.Name.ToLowerInvariant())
                {
                    case "onlyeditor":
                        result.EditorOnly = true;
                        break;
                    case "texture":
                        if (values.Count > 0)
                            result.Textures.Add(new OmsiSplineTexture { Path = System.IO.Path.Combine(folder, "texture", values[0].Trim()) });
                        break;
                    case "matl_alpha":
                        if (result.Textures.Count > 0 && values.Count > 0 && int.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var alpha))
                            result.Textures[result.Textures.Count - 1].UsesAlpha = alpha > 0;
                        break;
                    case "profile":
                        strip = values.Count > 0 && int.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var texture)
                            ? new OmsiProfileStrip { TextureIndex = texture }
                            : null;
                        if (strip != null)
                            result.Strips.Add(strip);
                        break;
                    case "halfcantwidth":
                        if (values.Count > 0 && double.TryParse(values[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var cantWidth) && cantWidth >= 0.0)
                            explicitCantWidth = cantWidth;
                        break;
                    case "heightprofile":
                        // Lateral start and end of a stretch with its own heights; the stretches say how far the cant reaches.
                        if (values.Count >= 2 && double.TryParse(values[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var heightFrom) &&
                            double.TryParse(values[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var heightTo))
                        {
                            heightLow = Math.Min(heightLow, heightFrom);
                            heightHigh = Math.Max(heightHigh, heightTo);
                        }
                        break;
                    case "terrainholeprofile":
                        result.TerrainHoles.Add(new List<double>());
                        break;
                    case "terrainholeprofilepnt":
                        // Points are x, z, y; only the lateral x matters for the shape seen from above.
                        if (result.TerrainHoles.Count > 0 && values.Count > 0 &&
                            double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var holeX))
                            result.TerrainHoles[result.TerrainHoles.Count - 1].Add(holeX);
                        break;
                    case "scaletexbylength":
                        if (result.Textures.Count > 0)
                            result.Textures[result.Textures.Count - 1].ScaleByLength = true;
                        break;
                    case "patchwork_chain":
                        if (result.Textures.Count > 0 && values.Count >= 4 &&
                            double.TryParse(values[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var segmentLength))
                            result.Textures[result.Textures.Count - 1].Patchwork = new OmsiPatchworkChain
                            {
                                SegmentLength = segmentLength, Chain = values[1].Trim(), Weights = values[2].Trim(), Invertable = values[3].Trim()
                            };
                        break;
                    case "rail_enh":
                        if (TryNumbers(values, 8, out var railValues))
                            result.RailEnhancements.Add(railValues);
                        break;
                    case "third_rail":
                        if (TryNumbers(values, 6, out var thirdValues))
                            result.ThirdRails.Add(thirdValues);
                        break;
                    case "path":
                    case "path_2":
                        // [path_2] has one more number than [path], which OMSI keeps beside it; the first five are the same.
                        // Kind, x, height, width and direction. A [path] that cannot be read, such as the one that opens a commented
                        // explanation in some profiles, is no lane and takes no number: the timetables of Berlin-Spandau name the
                        // first real lane of those profiles "path 0" (539 of 559 entries on them, ADR 093).
                        if (!(values.Count >= 5 && TryNumbers(values, out var laneValues)))
                            break;
                        var lane = new OmsiSplineLane { Kind = (int)laneValues[0], X = laneValues[1], Height = laneValues[2], Width = laneValues[3] };
                        if (int.TryParse(values[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var direction))
                            lane.Direction = direction;
                        result.Lanes.Add(lane);
                        break;
                    case "profilepnt":
                        if (strip != null && TryNumbers(values, out var numbers))
                            strip.Points.Add(new OmsiProfilePoint { X = numbers[0], Height = numbers[1], U = numbers[2], VPerMeter = numbers[3] });
                        break;
                }
            }
            result.Strips.RemoveAll(item => item.Points.Count < 2);
            result.TerrainHoles.RemoveAll(item => item.Count < 2);
            result.LineKind = Classify(result);
            MeasureEdges(result);
            result.HalfCantWidth = explicitCantWidth ?? Math.Max(-heightLow, heightHigh);
            return result;
        }

        private static void MeasureEdges(OmsiSplineProfile profile)
        {
            OmsiProfilePoint? left = null, right = null;
            foreach (var strip in profile.Strips)
                foreach (var point in strip.Points)
                {
                    if (!left.HasValue || point.X < left.Value.X)
                        left = point;
                    if (!right.HasValue || point.X > right.Value.X)
                        right = point;
                }
            if (!left.HasValue)
                return;
            profile.LeftEdge = left.Value.X;
            profile.RightEdge = right.Value.X;
            profile.EdgeHeight = (left.Value.Height + right.Value.Height) / 2.0;
        }

        /// <summary>
        /// Wires and fences are narrow: all points within <see cref="LineWidth"/> across. Wires hang at least
        /// <see cref="OverheadHeight"/> up; fences and walls rise at least <see cref="FenceHeight"/>, even with a narrow
        /// cap on top. Narrow low strips such as kerbs and road markings stay surfaces.
        /// </summary>
        private static OmsiSplineLineKind Classify(OmsiSplineProfile profile)
        {
            if (profile.EditorOnly || profile.Strips.Count == 0)
                return OmsiSplineLineKind.None;
            double left = double.MaxValue, right = double.MinValue, lowest = double.MaxValue, highest = double.MinValue;
            foreach (var strip in profile.Strips)
                foreach (var point in strip.Points)
                {
                    left = Math.Min(left, point.X);
                    right = Math.Max(right, point.X);
                    lowest = Math.Min(lowest, point.Height);
                    highest = Math.Max(highest, point.Height);
                }
            if (right - left > LineWidth)
                return OmsiSplineLineKind.None;
            if (lowest >= OverheadHeight)
                return OmsiSplineLineKind.Overhead;
            return highest - lowest >= FenceHeight ? OmsiSplineLineKind.Fence : OmsiSplineLineKind.None;
        }

        /// <summary>Profiles at most this wide across count as wires or fences.</summary>
        public const double LineWidth = 0.6;

        /// <summary>Narrow profiles at least this high count as fences or walls.</summary>
        public const double FenceHeight = 1.0;

        private static bool TryNumbers(List<string> values, int count, out double[] numbers)
        {
            numbers = new double[count];
            if (values.Count < count)
                return false;
            for (var index = 0; index < count; index++)
                if (!double.TryParse(values[index], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[index]))
                    return false;
            return true;
        }

        private static bool TryNumbers(List<string> values, out double[] numbers)
        {
            numbers = new double[4];
            if (values.Count < 4)
                return false;
            for (var index = 0; index < 4; index++)
                if (!double.TryParse(values[index], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[index]))
                    return false;
            return true;
        }
    }

    /// <summary>Triangles of one texture of a spline: positions (east, height, north), texture coordinates and indices.</summary>
    public sealed class OmsiSurfaceMesh
    {
        public int TextureIndex { get; internal set; }
        public List<double> Positions { get; } = new List<double>();
        public List<double> Uvs { get; } = new List<double>();
        public List<int> Triangles { get; } = new List<int>();

        public int VertexCount => Positions.Count / 3;
    }

    /// <summary>Extrudes spline profiles along a spline's plan-view curve.</summary>
    public static class OmsiSplineSurface
    {
        /// <summary>Strips narrower than this seen from above, such as kerb faces, are left out.</summary>
        public const double MinimumWidth = 0.02;

        /// <summary>Largest change of heading between two samples of a curve.</summary>
        private const double MaximumStepRadians = 2.0 * Math.PI / 180.0;

        /// <summary>
        /// Builds the surfaces a spline shows from above, one per texture. Positions are in metres relative to the
        /// spline's tile corner: x east, y height (spline height plus profile height), z north. A mirrored spline turns
        /// its cross-section over. With <paramref name="includeUpright"/> strips that stand upright, such as kerb faces,
        /// walls and fences, are built as well, for views from the side. With <paramref name="closeOpenEnds"/> an end without a
        /// neighbour gets an upright face down below the terrain (editor view only, see <see cref="AddEndFace"/>).
        /// </summary>
        public static List<OmsiSurfaceMesh> Build(OmsiSplineRecord spline, OmsiSplineProfile profile, bool includeUpright = false,
            bool closeOpenEnds = false)
        {
            return Build(spline, profile, includeUpright, closeOpenEnds, closeOpenEnds);
        }

        /// <summary>
        /// As above, with the end faces chosen per end: an end that lies on an object's connection point (a road piece or junction,
        /// <see cref="OmsiConnectionPoints"/>) has neighbour ID 0 as well but must stay open, or its face would stand in the object's join plane.
        /// </summary>
        public static List<OmsiSurfaceMesh> Build(OmsiSplineRecord spline, OmsiSplineProfile profile, bool includeUpright, bool closeStart, bool closeEnd)
        {
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));

            var meshes = new Dictionary<int, OmsiSurfaceMesh>();
            var length = spline.LengthMeters;
            if (!(length > 0.0) || double.IsInfinity(length))
                return new List<OmsiSurfaceMesh>();

            var turn = Math.Abs(spline.RadiusMeters) > 0.001 ? length / Math.Abs(spline.RadiusMeters) : 0.0;
            var steps = Math.Max(1, Math.Min(512, (int)Math.Ceiling(turn / MaximumStepRadians)));
            var halfCant = HalfCantWidthOf(profile);
            var stations = StationsOf(spline, steps, halfCant);
            var mirror = spline.IsMirrored ? -1.0 : 1.0;
            // A patchwork chain lays the texture of one slot part by part; the others run as usual.
            var patchwork = OmsiSplinePatchwork.For(profile, spline, steps);

            foreach (var strip in profile.Strips)
            {
                if (strip.TextureIndex < 0 || strip.TextureIndex >= profile.Textures.Count)
                    continue;
                if (!meshes.TryGetValue(strip.TextureIndex, out var mesh))
                {
                    mesh = new OmsiSurfaceMesh { TextureIndex = strip.TextureIndex };
                    meshes.Add(strip.TextureIndex, mesh);
                }
                for (var point = 0; point + 1 < strip.Points.Count; point++)
                {
                    var left = strip.Points[point];
                    var right = strip.Points[point + 1];
                    if (Math.Abs(right.X - left.X) < MinimumWidth && (!includeUpright || Math.Abs(right.Height - left.Height) < MinimumWidth))
                        continue;
                    if (patchwork != null && patchwork.Texture == strip.TextureIndex)
                        AddPatchworkRibbon(mesh, spline, left, right, mirror, patchwork, halfCant);
                    else
                        AddRibbon(mesh, spline, left, right, mirror, stations, halfCant, profile.Textures[strip.TextureIndex].ScaleByLength);
                }
            }

            if ((closeStart || closeEnd) && profile.LineKind == OmsiSplineLineKind.None)
            {
                if (closeStart && spline.PreviousId == 0)
                    AddEndFace(meshes, spline, profile, mirror, 0.0);
                if (closeEnd && spline.NextId == 0)
                    AddEndFace(meshes, spline, profile, mirror, length);
            }

            var result = new List<OmsiSurfaceMesh>();
            foreach (var mesh in meshes.Values)
                if (mesh.Triangles.Count > 0)
                    result.Add(mesh);
            return result;
        }

        /// <summary>How far an end face reaches below the lowest point of the cross-section.</summary>
        public const double EndFaceDepth = 0.5;

        /// <summary>
        /// An upright face across an open end of a spline, for the editor's views only (nothing of it reaches OMSI files): the contour
        /// of the cross-section, kerbs and pavements included, pulled down <see cref="EndFaceDepth"/> below its lowest point, so nobody
        /// looks under the surface into the terrain hole. Where strips overlap, the highest one shows. Faces are double-sided in the views.
        /// </summary>
        private static void AddEndFace(Dictionary<int, OmsiSurfaceMesh> meshes, OmsiSplineRecord spline, OmsiSplineProfile profile, double mirror, double distance)
        {
            var segments = new List<(int Texture, OmsiProfilePoint Left, OmsiProfilePoint Right, double ScaleV)>();
            var lowest = 0.0;
            var breaks = new List<double>();
            foreach (var strip in profile.Strips)
            {
                if (strip.TextureIndex < 0 || strip.TextureIndex >= profile.Textures.Count)
                    continue;
                foreach (var point in strip.Points)
                    lowest = Math.Min(lowest, point.Height);
                for (var point = 0; point + 1 < strip.Points.Count; point++)
                {
                    var a = strip.Points[point];
                    var b = strip.Points[point + 1];
                    if (Math.Abs(b.X - a.X) < MinimumWidth)
                        continue;
                    segments.Add(a.X < b.X ? (strip.TextureIndex, a, b, 0.0) : (strip.TextureIndex, b, a, 0.0));
                    breaks.Add(a.X);
                    breaks.Add(b.X);
                }
            }
            if (segments.Count == 0)
                return;
            breaks.Sort();
            var floor = lowest - EndFaceDepth;
            var halfCant = HalfCantWidthOf(profile);
            var offset = spline.ChainOffset ?? 0.0;
            for (var index = 0; index + 1 < breaks.Count; index++)
            {
                double from = breaks[index], to = breaks[index + 1];
                if (to - from < MinimumWidth)
                    continue;
                var middle = (from + to) * 0.5;
                var best = -1;
                var bestHeight = double.MinValue;
                for (var candidate = 0; candidate < segments.Count; candidate++)
                {
                    var segment = segments[candidate];
                    if (segment.Left.X > middle || segment.Right.X < middle)
                        continue;
                    var height = Interpolate(segment.Left, segment.Right, middle, point => point.Height);
                    if (height > bestHeight)
                    {
                        bestHeight = height;
                        best = candidate;
                    }
                }
                if (best < 0)
                    continue;
                var chosen = segments[best];
                if (!meshes.TryGetValue(chosen.Texture, out var mesh))
                {
                    mesh = new OmsiSurfaceMesh { TextureIndex = chosen.Texture };
                    meshes.Add(chosen.Texture, mesh);
                }
                var first = mesh.VertexCount;
                foreach (var x in new[] { from, to })
                {
                    var top = new OmsiProfilePoint
                    {
                        X = x,
                        Height = Interpolate(chosen.Left, chosen.Right, x, point => point.Height),
                        U = Interpolate(chosen.Left, chosen.Right, x, point => point.U),
                        VPerMeter = chosen.Left.VPerMeter
                    };
                    var scaleByLength = profile.Textures[chosen.Texture].ScaleByLength;
                    var v = scaleByLength ? spline.LengthShare(distance) * top.VPerMeter * mirror : top.VPerMeter * (distance + offset) * mirror;
                    v -= Math.Floor(v);
                    AddVertex(mesh, spline, Skewed(spline, distance, x * mirror), x * mirror, top, halfCant, v);
                    var bottom = new OmsiProfilePoint { X = x, Height = floor, U = top.U, VPerMeter = top.VPerMeter };
                    AddVertex(mesh, spline, Skewed(spline, distance, x * mirror), x * mirror, bottom, halfCant, v);
                }
                // Four vertices: top and bottom at each of the two edges; both faces are drawn, so the winding does not matter.
                mesh.Triangles.AddRange(new[] { first, first + 1, first + 2, first + 2, first + 1, first + 3 });
            }
        }

        private static double Interpolate(OmsiProfilePoint left, OmsiProfilePoint right, double x, Func<OmsiProfilePoint, double> value)
        {
            var share = Math.Max(0.0, Math.Min(1.0, (x - left.X) / (right.X - left.X)));
            return value(left) + (value(right) - value(left)) * share;
        }

        /// <summary>
        /// The terrain holes of a spline seen from above: each piece between two neighbouring hole points swept along the
        /// spline, as triangles relative to the spline's tile corner (x east, y height, z north).
        /// </summary>
        public static OmsiSurfaceMesh BuildTerrainHoles(OmsiSplineRecord spline, OmsiSplineProfile profile)
        {
            var mesh = new OmsiSurfaceMesh();
            var length = spline.LengthMeters;
            if (profile.TerrainHoles.Count == 0 || !(length > 0.0) || double.IsInfinity(length))
                return mesh;
            var turn = Math.Abs(spline.RadiusMeters) > 0.001 ? length / Math.Abs(spline.RadiusMeters) : 0.0;
            var halfCant = HalfCantWidthOf(profile);
            var steps = StationsOf(spline, Math.Max(1, Math.Min(512, (int)Math.Ceiling(turn / MaximumStepRadians))), halfCant);
            var mirror = spline.IsMirrored ? -1.0 : 1.0;
            foreach (var hole in profile.TerrainHoles)
                for (var point = 0; point + 1 < hole.Count; point++)
                    if (Math.Abs(hole[point + 1] - hole[point]) >= MinimumWidth)
                        AddRibbon(mesh, spline, new OmsiProfilePoint { X = hole[point] }, new OmsiProfilePoint { X = hole[point + 1] }, mirror, steps, halfCant);
            return mesh;
        }

        /// <summary>
        /// The terrain OMSI cuts away under a spline marked with [spline_terrain_align] or [spline_terrain_align_2]: its
        /// contour, the widths its strips cover seen from above. Widths without a strip, such as a grass verge between a
        /// road and its pavement, keep their terrain. Each covered width shrinks by <paramref name="insetMeters"/> on both
        /// sides, so the terrain reaches under its edges; widths left without area are dropped.
        /// </summary>
        public static OmsiSurfaceMesh BuildAlignmentHole(OmsiSplineRecord spline, OmsiSplineProfile profile, double insetMeters = 0.0)
        {
            var mesh = new OmsiSurfaceMesh();
            var length = spline.LengthMeters;
            if (!(length > 0.0) || double.IsInfinity(length))
                return mesh;
            var widths = new List<KeyValuePair<double, double>>();
            foreach (var strip in profile.Strips)
                for (var point = 0; point + 1 < strip.Points.Count; point++)
                {
                    var left = Math.Min(strip.Points[point].X, strip.Points[point + 1].X);
                    var right = Math.Max(strip.Points[point].X, strip.Points[point + 1].X);
                    if (right - left >= MinimumWidth)
                        widths.Add(new KeyValuePair<double, double>(left, right));
                }
            if (widths.Count == 0)
                return mesh;
            widths.Sort((first, second) => first.Key.CompareTo(second.Key));
            var merged = new List<KeyValuePair<double, double>> { widths[0] };
            for (var index = 1; index < widths.Count; index++)
            {
                var last = merged[merged.Count - 1];
                if (widths[index].Key <= last.Value + MinimumWidth)
                    merged[merged.Count - 1] = new KeyValuePair<double, double>(last.Key, Math.Max(last.Value, widths[index].Value));
                else
                    merged.Add(widths[index]);
            }

            var turn = Math.Abs(spline.RadiusMeters) > 0.001 ? length / Math.Abs(spline.RadiusMeters) : 0.0;
            var halfCant = HalfCantWidthOf(profile);
            var steps = StationsOf(spline, Math.Max(1, Math.Min(512, (int)Math.Ceiling(turn / MaximumStepRadians))), halfCant);
            // An open end has no face down to the ground, so the terrain reaches under it like under the edges.
            var startTrim = spline.PreviousId == 0 ? insetMeters : 0.0;
            var endTrim = spline.NextId == 0 ? insetMeters : 0.0;
            if (length - startTrim - endTrim < MinimumWidth)
                return mesh;
            foreach (var width in merged)
                if (width.Value - width.Key - 2.0 * insetMeters >= MinimumWidth)
                    AddRibbon(mesh, spline, new OmsiProfilePoint { X = width.Key + insetMeters }, new OmsiProfilePoint { X = width.Value - insetMeters },
                        spline.IsMirrored ? -1.0 : 1.0, steps, halfCant, false, startTrim, endTrim);
            return mesh;
        }

        /// <summary>
        /// The share of a scale-by-length texture at a ribbon's step: step over steps, as OMSI lays it on a whole spline; on a section cut
        /// from a longer spline the whole spline's share there (<see cref="OmsiSplineRecord.LengthShare"/>).
        /// </summary>
        private static double ScaleShare(OmsiSplineRecord spline, int step, int steps)
        {
            return spline.ScaleLengthMeters.HasValue ? spline.LengthShare(spline.LengthMeters * step / steps) : (double)step / steps;
        }

        /// <summary>One piece of the cross-section swept along the spline as a band of quads.</summary>
        private static void AddRibbon(OmsiSurfaceMesh mesh, OmsiSplineRecord spline, OmsiProfilePoint left, OmsiProfilePoint right,
            double mirror, int steps, double halfCant, bool scaleByLength = false, double startTrim = 0.0, double endTrim = 0.0)
        {
            var first = mesh.VertexCount;
            var offset = spline.ChainOffset ?? 0.0;
            // Whole repeats of the texture change nothing where both points share one scale: leaving them out keeps v small on a long chain.
            var whole = !scaleByLength && left.VPerMeter == right.VPerMeter ? Math.Floor(left.VPerMeter * offset * mirror) : 0.0;
            for (var step = 0; step <= steps; step++)
            {
                var nominal = startTrim + (spline.LengthMeters - startTrim - endTrim) * step / steps;
                foreach (var point in new[] { left, right })
                {
                    var across = point.X * mirror;
                    var distance = Skewed(spline, nominal, across);
                    AddVertex(mesh, spline, distance, across, point, halfCant,
                        scaleByLength ? ScaleShare(spline, step, steps) * point.VPerMeter * mirror : point.VPerMeter * (distance + offset) * mirror - whole);
                }
            }
            for (var step = 0; step < steps; step++)
            {
                var a = first + step * 2;
                mesh.Triangles.Add(a);
                mesh.Triangles.Add(a + 2);
                mesh.Triangles.Add(a + 1);
                mesh.Triangles.Add(a + 1);
                mesh.Triangles.Add(a + 2);
                mesh.Triangles.Add(a + 3);
            }
        }

        /// <summary>
        /// A strip laid with the parts of a patchwork chain: every stretch has vertices of its own, so the texture part changes where one
        /// stretch ends and the next begins (a part laid backwards runs its v the other way).
        /// </summary>
        private static void AddPatchworkRibbon(OmsiSurfaceMesh mesh, OmsiSplineRecord spline, OmsiProfilePoint left, OmsiProfilePoint right, double mirror,
            OmsiSplinePatchwork patchwork, double halfCant)
        {
            var stations = patchwork.Stations;
            for (var index = 0; index < stations; index++)
            {
                var block = index / patchwork.PerStretch;
                var part = patchwork.Order[Math.Min(block, patchwork.Order.Length - 1)];
                var partStart = (Math.Abs(part) - 1) / (double)patchwork.Parts;
                var first = mesh.VertexCount;
                for (var end = 0; end < 2; end++)
                {
                    var nominal = spline.LengthMeters * (index + end) / stations;
                    var run = (double)(index + end - block * patchwork.PerStretch);
                    if (part < 0)
                        run = patchwork.PerStretch - run;
                    var v = run / (patchwork.PerStretch * patchwork.Parts) + partStart;
                    foreach (var point in new[] { left, right })
                    {
                        var across = point.X * mirror;
                        AddVertex(mesh, spline, Skewed(spline, nominal, across), across, point, halfCant, v * mirror);
                    }
                }
                mesh.Triangles.Add(first);
                mesh.Triangles.Add(first + 2);
                mesh.Triangles.Add(first + 1);
                mesh.Triangles.Add(first + 1);
                mesh.Triangles.Add(first + 2);
                mesh.Triangles.Add(first + 3);
            }
        }

        /// <summary>
        /// The distance along the spline a cross-section point lies at: a cross-section is shifted along the spline by its lateral
        /// distance times the skew, which runs evenly from its value at the start to the one at the end (Omsi.exe sub_5aaef4).
        /// </summary>
        private static double Skewed(OmsiSplineRecord spline, double distance, double across)
        {
            var start = spline.SkewStart ?? 0.0;
            var end = spline.SkewEnd ?? 0.0;
            if (start == 0.0 && end == 0.0)
                return distance;
            var share = spline.LengthMeters > 0.0 ? distance / spline.LengthMeters : 0.0;
            var skew = start * (1.0 - share) + end * share;
            return double.IsNaN(skew) || double.IsInfinity(skew) ? distance : distance + across * Math.Max(-32.0, Math.Min(32.0, skew));
        }

        /// <summary>The spline's rendered base height at a distance along it, interpolated linearly between its ends.</summary>
        public static double BaseHeightAt(OmsiSplineRecord spline, double distance)
        {
            var share = spline.LengthMeters > 0.0 ? distance / spline.LengthMeters : 0.0;
            return spline.Height + (spline.EndHeight - spline.Height) * share;
        }

        /// <summary>
        /// How many stations a ribbon is swept with: the turn steps, and where the height bends (a gradient changing along the spline or a
        /// [spline_h]) or the cant changes, also one every <see cref="MaximumBendStepRadians"/> of vertical bend and at least one every
        /// <see cref="MaximumStationMeters"/>, as openOMSI counts them (spline_station_count), so the surface follows its height there.
        /// Where the turn steps already keep the surface within <see cref="HeightTolerance"/> of its height (a gradient or cant
        /// that changes only by a trace, as many splines of large maps do), no further stations are added.
        /// </summary>
        private static int StationsOf(OmsiSplineRecord spline, int turnSteps, double halfCant)
        {
            var length = spline.LengthMeters;
            var bends = (spline.IsSplineH || spline.GradientStartPercent != spline.GradientEndPercent) && ChordError(spline, turnSteps) >= HeightTolerance;
            // A cant changing along a stretch twists it; between two stations the middle of the edge misses by a quarter of the change.
            var twist = Math.Abs(spline.CantEndPercent - spline.CantStartPercent) / 100.0 * Math.Max(0.0, halfCant) / turnSteps / 4.0;
            if (!bends && !(twist >= HeightTolerance))
                return turnSteps;
            var steps = Math.Max(turnSteps, (int)Math.Ceiling(length / MaximumStationMeters));
            if (bends)
            {
                // The bend is the change of slope over the spline (rise per metre, about radians for small gradients).
                var bend = 0.0;
                var previous = spline.GradientAtPercent(0.0);
                for (var sample = 1; sample <= 8; sample++)
                {
                    var next = spline.GradientAtPercent(length * sample / 8.0);
                    bend += Math.Abs(next - previous) / 100.0;
                    previous = next;
                }
                steps = Math.Max(steps, (int)Math.Ceiling(bend / MaximumBendStepRadians));
            }
            return Math.Max(1, Math.Min(512, steps));
        }

        /// <summary>How far the centre line's height strays from straight lines between <paramref name="steps"/> even stations, at most.</summary>
        private static double ChordError(OmsiSplineRecord spline, int steps)
        {
            var length = spline.LengthMeters;
            var error = 0.0;
            for (var step = 0; step < steps; step++)
            {
                double from = length * step / steps, to = length * (step + 1) / steps;
                double low = spline.HeightAt(from), high = spline.HeightAt(to);
                for (var sample = 1; sample < 4; sample++)
                {
                    var share = sample / 4.0;
                    error = Math.Max(error, Math.Abs(spline.HeightAt(from + (to - from) * share) - (low + (high - low) * share)));
                }
            }
            return error;
        }

        /// <summary>How far a drawn surface may stray from its height between stations before more stations are added.</summary>
        private const double HeightTolerance = 0.01;

        /// <summary>The half cant width a profile tilts over: its own, else the default of a spline without one.</summary>
        private static double HalfCantWidthOf(OmsiSplineProfile profile)
            => profile?.HalfCantWidth ?? OmsiSplineRecord.DefaultHalfCantWidth;

        private const double MaximumStationMeters = 10.0;
        private const double MaximumBendStepRadians = 0.5 * Math.PI / 180.0;

        /// <summary>
        /// A vertex of a ribbon at a distance along the spline and across it; the height is the spline's surface height there, with its
        /// gradient and cant as openOMSI draws it (<see cref="OmsiSplineRecord.SurfaceHeightAt"/>), plus the profile height.
        /// </summary>
        private static void AddVertex(OmsiSurfaceMesh mesh, OmsiSplineRecord spline, double distance, double across, OmsiProfilePoint point,
            double halfCant, double v)
        {
            var height = spline.SurfaceHeightAt(distance, across, halfCant);
            OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var position, out var heading);
            // The right-hand side of the travel direction: heading 0 runs north, so right is east.
            mesh.Positions.Add(position.X + Math.Cos(heading) * across);
            mesh.Positions.Add(height + point.Height);
            mesh.Positions.Add(position.Y - Math.Sin(heading) * across);
            mesh.Uvs.Add(point.U);
            mesh.Uvs.Add(v);
        }
    }

    /// <summary>
    /// Reads and caches the spline profiles of one OMSI installation by asset path, as tile files name them.
    /// </summary>
    public sealed class OmsiSplineProfileCatalog
    {
        private readonly object gate = new object();
        private readonly string installationRoot;
        private readonly Dictionary<string, OmsiSplineProfile> profiles = new Dictionary<string, OmsiSplineProfile>(StringComparer.OrdinalIgnoreCase);

        public OmsiSplineProfileCatalog(string installationRoot)
        {
            this.installationRoot = System.IO.Path.GetFullPath(installationRoot);
        }

        /// <summary>The normalized installation root directory this catalog resolves asset paths against.</summary>
        public string InstallationRoot => installationRoot;

        /// <summary>Problems met while reading, one per file.</summary>
        public List<string> Problems { get; } = new List<string>();

        /// <summary>Returns a thread-safe snapshot of problems met while reading.</summary>
        public IReadOnlyList<string> SnapshotProblems()
        {
            lock (gate)
                return Problems.ToArray();
        }

        /// <summary>Returns true if a profile entry for <paramref name="assetPath"/> is already cached.</summary>
        public bool TryGetCached(string assetPath, out OmsiSplineProfile profile)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                profile = null;
                return false;
            }
            lock (gate)
                return profiles.TryGetValue(assetPath, out profile);
        }

        /// <summary>Removes <paramref name="assetPath"/> from the cache so the next <see cref="Get"/> reads it from disk.</summary>
        public void Invalidate(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return;
            lock (gate)
                profiles.Remove(assetPath);
        }

        /// <summary>Clears all cached profiles and recorded problems.</summary>
        public void Clear()
        {
            lock (gate)
            {
                profiles.Clear();
                Problems.Clear();
            }
        }

        /// <summary>The profile, or null when the file is missing or unreadable; the reason goes to <see cref="Problems"/>.</summary>
        public OmsiSplineProfile Get(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return null;
            lock (gate)
                if (profiles.TryGetValue(assetPath, out var cached))
                    return cached;

            OmsiSplineProfile profile = null;
            string problem = null;
            try
            {
                var path = OmsiRelativePath.ResolveExistingFile(installationRoot, assetPath);
                if (path != null)
                    profile = OmsiSplineProfile.Parse(File.ReadAllBytes(path), assetPath);
                else
                    problem = assetPath + " not found";
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                problem = assetPath + ": " + exception.Message;
            }
            lock (gate)
            {
                if (profiles.TryGetValue(assetPath, out var existing))
                    return existing;
                if (problem != null)
                    Problems.Add(problem);
                profiles.Add(assetPath, profile);
                return profile;
            }
        }
    }
}
