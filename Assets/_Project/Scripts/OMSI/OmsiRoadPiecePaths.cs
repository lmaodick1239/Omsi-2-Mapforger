using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// The AI paths of a road piece with one mouth (ADR 106, M1 step 6, design 4.1 and 4.2), in the piece's frame (x right, y forward from the
    /// mouth point, heights over <see cref="OmsiRoadPieceFrame.OriginHeight"/>), each with its stable key (<see cref="OmsiPathKeys"/>):
    /// <list type="bullet">
    /// <item>The main road's lanes run through as arcs of radius R − t with the road's gradient and cant, always cut at both corners of the
    /// mouth (parts 0, 1, 2), whichever turns there are, so a key names the same stretch whatever turns are picked.</item>
    /// <item>Turns join those cuts and the side road's lanes at the arm's start in two arcs; indicators from 30°. Turns across a raised median
    /// are not made.</item>
    /// <item>The side road's lanes run from the arm's start to the port, ending exactly where the side spline's lanes start, cut where the arm's
    /// ramp begins and halfway along it.</item>
    /// <item>Lanes beside the carriageway on the mouth's side (footpaths, cycle paths) do what their layer does: round the corner into the side
    /// road's matching lane in straight pieces, across the mouth (with its setback), or end at the corner with a warning.</item>
    /// </list>
    /// The order keeps the paths of the piece before at their places (<see cref="OmsiPathKeys.Order"/>); <see cref="Mapping"/> says where each
    /// old path went, for [rule]s and timetables.
    /// <para>The parts of a lane along an arm are fixed by what the lane does, never by how long a stretch is, so a kept key always names the
    /// same stretch (only its geometry may move) and a stretch of another kind gets another key, which counts as gone: main road 0 before the
    /// upstream corner, 1 between the corners, 2 after the downstream one; a layer that ends or goes round a corner 3 before it and 5 after;
    /// a layer across the mouth with a setback 6 before its first S-bend, 7 between, 8 after, 10 + k and 20 + k the
    /// <see cref="BendPieces"/> pieces of the upstream and downstream bend; the arm 0 before its ramp, 1 and 2 the ramp's halves, 3 the
    /// whole arm when its ramp is too short to cut. Over a crossing (ADR 106, M1.9) an arc of a turn, or a part of a footpath on the
    /// crossing's ramp, is cut where the surface bends; its pieces are keyed <c>key.c0</c>, <c>key.c1</c> … and the uncut key is gone, so a
    /// part that is not cut keeps its key and its stretch.</para>
    /// </summary>
    public sealed class OmsiRoadPiecePaths
    {
        /// <summary>Turns get an indicator from this angle on, as in junctions.</summary>
        public const double BlinkerDegrees = 30.0;

        /// <summary>A path round a corner is laid as this many straight pieces, always, so its keys stay when the corner changes.</summary>
        public const int CornerPieces = 6;

        /// <summary>A path across a setback's S-bend is laid as this many straight pieces.</summary>
        public const int BendPieces = 4;

        /// <summary>The cuts of a main lane stay this far from each other and from the piece's ends, so no part is ever left out.</summary>
        public const double MinimumPartMeters = 0.02;

        // The fixed parts of a lane along an arm (see the class remarks).
        internal const int BeforeCorners = 0, BetweenCorners = 1, AfterCorners = 2, BeforeCorner = 3, AfterCorner = 5;
        internal const int BeforeBend = 6, BetweenBends = 7, AfterBend = 8, UpstreamBend = 10, DownstreamBend = 20;
        internal const int BeforeRamp = 0, RampFirstHalf = 1, RampSecondHalf = 2;

        private OmsiRoadPiecePaths()
        {
        }

        /// <summary>The keys in path order (position = path index).</summary>
        public List<string> Keys { get; } = new List<string>();

        /// <summary>The paths in the same order.</summary>
        public List<OmsiJunctionPath> Paths { get; } = new List<OmsiJunctionPath>();

        /// <summary>The length of each path in path order, as timetables name it (<see cref="OmsiPathKeys.RemapTimetable"/>).</summary>
        public List<double> Lengths => Paths.ConvertAll(path => path.LengthMeters);

        /// <summary>Where the paths of the piece before went (from <see cref="OmsiRoadPieceDefinition.PathKeys"/>).</summary>
        public OmsiPathKeyMapping Mapping { get; private set; }

        public List<string> Warnings { get; } = new List<string>();

        /// <summary>The path of a key, or null.</summary>
        public OmsiJunctionPath this[string key]
        {
            get
            {
                var index = Keys.IndexOf(key);
                return index < 0 ? null : Paths[index];
            }
        }

        /// <summary>
        /// The paths of a built layout. The profiles are those the layout was built from; <paramref name="mainLayers"/> and
        /// <paramref name="sideLayers"/> as the splines show them. <paramref name="connections"/> picks the turns by lane connection key
        /// (<see cref="OmsiLaneConnections.Key(int, int, int, int)"/>, arms as in <see cref="OmsiPathKeys"/>); null makes every turn.
        /// </summary>
        public static OmsiRoadPiecePaths Build(OmsiRoadPieceLayout layout, OmsiRoadPieceDefinition definition, OmsiSplineProfile mainProfile,
            OmsiCrossSectionLayers mainLayers, OmsiSplineProfile sideProfile, OmsiCrossSectionLayers sideLayers, ICollection<string> connections = null)
        {
            if (layout == null)
                throw new ArgumentNullException(nameof(layout));
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            if (mainProfile == null)
                throw new ArgumentNullException(nameof(mainProfile));
            if (mainLayers == null)
                throw new ArgumentNullException(nameof(mainLayers));
            if (sideProfile == null)
                throw new ArgumentNullException(nameof(sideProfile));
            if (sideLayers == null)
                throw new ArgumentNullException(nameof(sideLayers));
            if (!layout.IsBuilt || layout.Frame == null || layout.Arm == null || layout.Corners.Count != 2)
                throw new ArgumentException("The layout is not built.", nameof(layout));
            var result = new OmsiRoadPiecePaths();
            var builder = new Builder(result, layout, definition, mainProfile, mainLayers, sideProfile, sideLayers, connections);
            builder.Run();
            result.Mapping = OmsiPathKeys.Order(definition.PathKeys, builder.MadeKeys);
            foreach (var key in result.Mapping.Keys)
            {
                result.Keys.Add(key);
                result.Paths.Add(builder.Made[key]);
            }
            return result;
        }

        /// <summary>A lane of a profile as its spline shows it (mirrored: on the other side, the other way round).</summary>
        private struct Lane
        {
            public int Index, Kind, Direction;
            public double X, Height, Width;
        }

        private sealed class Builder
        {
            private readonly OmsiRoadPiecePaths result;
            private readonly OmsiRoadPieceLayout layout;
            private readonly OmsiRoadPieceFrame frame;
            private readonly OmsiRoadPieceDefinition definition;
            private readonly OmsiCrossSectionLayers mainLayers, sideLayers;
            private readonly ICollection<string> connections;
            private readonly List<Lane> mainLanes = new List<Lane>();
            private readonly List<Lane> sideLanes = new List<Lane>();
            private readonly double sigma, length, upStation, downStation, armStart, armEnd, rampStart;
            private readonly double upCut, downCut;
            private readonly double dirX, dirY, armHeading;
            private double mainLeft = double.MaxValue, mainRight = double.MinValue, sideLeft = double.MaxValue, sideRight = double.MinValue;

            public readonly List<string> MadeKeys = new List<string>();
            public readonly Dictionary<string, OmsiJunctionPath> Made = new Dictionary<string, OmsiJunctionPath>(StringComparer.Ordinal);

            public Builder(OmsiRoadPiecePaths result, OmsiRoadPieceLayout layout, OmsiRoadPieceDefinition definition, OmsiSplineProfile mainProfile,
                OmsiCrossSectionLayers mainLayers, OmsiSplineProfile sideProfile, OmsiCrossSectionLayers sideLayers, ICollection<string> connections)
            {
                this.result = result;
                this.layout = layout;
                frame = layout.Frame;
                this.definition = definition;
                this.mainLayers = mainLayers;
                this.sideLayers = sideLayers;
                this.connections = connections;
                sigma = definition.Mouths[0].Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                length = frame.Length;
                foreach (var corner in layout.Corners)
                    if (corner.Upstream)
                        upStation = corner.MainStation;
                    else
                        downStation = corner.MainStation;
                // Main lanes are cut at both corners; a corner at the piece's very end still leaves a short part, so no key is ever left out.
                upCut = Math.Max(MinimumPartMeters, Math.Min(upStation, length - 2.0 * MinimumPartMeters));
                downCut = Math.Max(upCut + MinimumPartMeters, Math.Min(downStation, length - MinimumPartMeters));
                var arm = layout.Arm;
                armStart = arm.Start;
                armEnd = arm.Length;
                rampStart = Math.Max(armStart, Math.Min(arm.RampStart, armEnd));
                dirX = arm.DirectionX;
                dirY = arm.DirectionY;
                armHeading = Math.Atan2(dirX, dirY) * 180.0 / Math.PI;
                Read(mainProfile, mainLayers.Mirrored, mainLanes);
                Read(sideProfile, sideLayers.Mirrored, sideLanes);
                foreach (var layer in mainLayers.Layers)
                    if (layer.Side == OmsiLayerSide.Centre)
                    {
                        mainLeft = Math.Min(mainLeft, Math.Min(layer.Left, layer.Right));
                        mainRight = Math.Max(mainRight, Math.Max(layer.Left, layer.Right));
                    }
                foreach (var layer in sideLayers.Layers)
                    if (layer.Side == OmsiLayerSide.Centre)
                    {
                        sideLeft = Math.Min(sideLeft, Math.Min(layer.Left, layer.Right));
                        sideRight = Math.Max(sideRight, Math.Max(layer.Left, layer.Right));
                    }
            }

            private static void Read(OmsiSplineProfile profile, bool mirrored, List<Lane> lanes)
            {
                for (var index = 0; index < profile.Lanes.Count; index++)
                {
                    var lane = profile.Lanes[index];
                    if (lane.Kind == OmsiSplineProfile.UnreadableLane)
                        continue;
                    lanes.Add(new Lane
                    {
                        Index = index, Kind = lane.Kind, Width = lane.Width, Height = lane.Height, X = mirrored ? -lane.X : lane.X,
                        Direction = mirrored && lane.Direction != 2 ? 1 - lane.Direction : lane.Direction
                    });
                }
            }

            private List<string> Warnings => result.Warnings;

            public void Run()
            {
                var turns = new List<Action>();
                PlanTurns(turns);
                foreach (var lane in mainLanes)
                {
                    if (!OnMainCarriageway(lane.X) && OnMouthSide(lane.X))
                        BesideLane(lane);
                    else
                        CutLane(lane, lane.X);
                }
                foreach (var lane in sideLanes)
                    ArmLane(lane);
                foreach (var turn in turns)
                    turn();
            }

            // ---- Where lanes lie ----

            private bool OnMainCarriageway(double x) => x >= mainLeft - 0.01 && x <= mainRight + 0.01;
            private bool OnSideCarriageway(double x) => x >= sideLeft - 0.01 && x <= sideRight + 0.01;
            private bool OnMouthSide(double x) => sigma > 0 ? x > mainRight + 0.01 : x < mainLeft - 0.01;

            private static OmsiCrossSectionLayer LayerOf(OmsiCrossSectionLayers layers, double x, int index = -1)
            {
                OmsiCrossSectionLayer found = null;
                foreach (var layer in layers.Layers)
                {
                    if (index >= 0 && layer.Index != index)
                        continue;
                    double low = Math.Min(layer.Left, layer.Right), high = Math.Max(layer.Left, layer.Right);
                    if (x < low - 0.01 || x > high + 0.01)
                        continue;
                    if (found == null || Math.Abs(found.Width) < 1e-6 && Math.Abs(layer.Width) > 1e-6)
                        found = layer;
                }
                return found;
            }

            // ---- Geometry ----

            /// <summary>The main road's heading at a station in piece-local degrees (clockwise from forward), in the direction of increasing s.</summary>
            private double HeadingAt(double station)
            {
                return frame.Radius == 0.0 ? 0.0 : (station - frame.MouthStation) / frame.Radius * 180.0 / Math.PI;
            }

            private void MainPoint(double station, double t, out double x, out double y)
            {
                frame.ToLocal(station, t, out x, out y);
            }

            /// <summary>A point along the arm's axis, <paramref name="t"/> to the right of the side road as its spline shows it.</summary>
            private void ArmPoint(double distance, double t, out double x, out double y)
            {
                x = dirX * distance + dirY * t;
                y = dirY * distance - dirX * t;
            }

            private double MainHeight(double x, double y, double laneHeight)
            {
                frame.ToCurve(x, y, out var station, out var t);
                return frame.SurfaceHeight(station, t) + laneHeight;
            }

            private double ArmHeight(double x, double y, double laneHeight)
            {
                return layout.HeightAt(x, y, layout.BaseHeight + laneHeight - layout.SideRoadHeight, laneHeight);
            }

            /// <summary>
            /// Over the main road's carriageway and the layers beside it the main road's surface, past its edge the mouth's; over a
            /// crossing (a sidewalk across the mouth) the crossing as lowered there, inside it the carriageway's.
            /// </summary>
            private double TurnHeight(double x, double y, double mainLaneHeight, double sideLaneHeight)
            {
                frame.ToCurve(x, y, out var station, out var t);
                var crossing = layout.Crossing;
                var inner = crossing != null ? sigma * crossing.InnerT : sigma * frame.OriginT;
                if (sigma * t <= inner + 1e-6)
                    return frame.SurfaceHeight(station, t) + mainLaneHeight;
                var height = ArmHeight(x, y, sideLaneHeight);
                return crossing != null ? height + crossing.Above(station, t) : height;
            }

            /// <summary>The piece of a main lane from one station to another at t, in the direction of travel.</summary>
            private OmsiSplinePiece MainPiece(double from, double to, double t, bool forward)
            {
                var radius = frame.Radius;
                var scale = radius == 0.0 ? 1.0 : Math.Abs(radius - t) / Math.Abs(radius);
                var start = forward ? from : to;
                MainPoint(start, t, out var x, out var y);
                return new OmsiSplinePiece
                {
                    StartX = x, StartY = y, HeadingDegrees = HeadingAt(start) + (forward ? 0.0 : 180.0),
                    RadiusMeters = radius == 0.0 ? 0.0 : forward ? radius - t : -(radius - t), LengthMeters = Math.Abs(to - from) * scale
                };
            }

            private static void EndOf(OmsiSplinePiece piece, out double x, out double y)
            {
                piece.PointAt(piece.LengthMeters, out x, out y, out _);
            }

            private static OmsiSplinePiece Reversed(OmsiSplinePiece piece)
            {
                EndOf(piece, out var x, out var y);
                return new OmsiSplinePiece
                {
                    StartX = x, StartY = y, HeadingDegrees = OmsiRoadPlanner.EndHeading(piece) + 180.0, RadiusMeters = -piece.RadiusMeters, LengthMeters = piece.LengthMeters
                };
            }

            /// <summary>The two arcs from one point and heading to another; a single arc is halved, so a turn always has two parts.</summary>
            private static List<OmsiSplinePiece> TwoArcs(double startX, double startY, double startHeading, double endX, double endY, double endHeading)
            {
                var arcs = OmsiRoadPlanner.Biarc(startX, startY, startHeading, endX, endY, endHeading);
                if (arcs.Count >= 2)
                    return arcs;
                var whole = arcs[0];
                var half = whole.LengthMeters * 0.5;
                whole.PointAt(half, out var midX, out var midY, out _);
                var first = new OmsiSplinePiece { StartX = whole.StartX, StartY = whole.StartY, HeadingDegrees = whole.HeadingDegrees, RadiusMeters = whole.RadiusMeters, LengthMeters = half };
                var second = new OmsiSplinePiece
                {
                    StartX = midX, StartY = midY, HeadingDegrees = OmsiRoadPlanner.EndHeading(first), RadiusMeters = whole.RadiusMeters, LengthMeters = whole.LengthMeters - half
                };
                return new List<OmsiSplinePiece> { first, second };
            }

            /// <summary>
            /// Adds a path along <paramref name="piece"/>: its height at the start and the rise per metre at both ends from <paramref name="height"/>
            /// (metres along the piece to height), the end rise set so the path ends exactly at the height there.
            /// </summary>
            private void Emit(string key, OmsiSplinePiece piece, Lane lane, int direction, int blinker, Func<double, double> height, string wayThrough = null,
                bool startsWay = false)
            {
                if (Made.ContainsKey(key))
                    throw new InvalidOperationException("The path key " + key + " is made twice.");
                var total = piece.LengthMeters;
                var startHeight = height(0.0);
                var endHeight = height(total);
                double first = 0.0, last = 0.0;
                if (total > 1e-6)
                {
                    var step = Math.Min(0.5, total / 4.0);
                    first = (height(step) - startHeight) / step;
                    last = (endHeight - height(total - step)) / step;
                    var mean = (endHeight - startHeight) / total;
                    var correction = mean - (first + last) * 0.5;
                    first += correction;
                    last += correction;
                }
                MadeKeys.Add(key);
                Made[key] = new OmsiJunctionPath
                {
                    X = piece.StartX, Y = piece.StartY, Height = startHeight, HeadingDegrees = Normalize360(piece.HeadingDegrees), RadiusMeters = piece.RadiusMeters,
                    LengthMeters = total, Kind = lane.Kind, Width = lane.Width, Direction = direction, Blinker = blinker, GradientStart = first, GradientEnd = last,
                    WayThrough = wayThrough, StartsWay = startsWay
                };
            }

            private static double Normalize360(double degrees)
            {
                var value = degrees % 360.0;
                if (value < 0.0)
                    value += 360.0;
                return Math.Abs(value - 360.0) < 1e-9 ? 0.0 : value;
            }

            /// <summary>Adds a chain of pieces as paths <paramref name="keyOf"/>(k), heights from a plan point, corrected so the ends meet <paramref name="from"/> and <paramref name="to"/>.</summary>
            private void EmitChain(List<OmsiSplinePiece> pieces, Func<int, string> keyOf, Lane lane, int direction, int blinker, Func<double, double, double> planHeight,
                double from, double to, string wayThrough = null)
            {
                var total = 0.0;
                foreach (var piece in pieces)
                    total += piece.LengthMeters;
                var startRaw = planHeight(pieces[0].StartX, pieces[0].StartY);
                EndOf(pieces[pieces.Count - 1], out var endX, out var endY);
                var endRaw = planHeight(endX, endY);
                var before = 0.0;
                for (var index = 0; index < pieces.Count; index++)
                {
                    var piece = pieces[index];
                    var offset = before;
                    Emit(keyOf(index), piece, lane, direction, blinker, along =>
                    {
                        piece.PointAt(along, out var x, out var y, out _);
                        var share = total > 1e-9 ? (offset + along) / total : 0.0;
                        return planHeight(x, y) + (1.0 - share) * (from - startRaw) + share * (to - endRaw);
                    }, wayThrough, index == 0);
                    before += piece.LengthMeters;
                }
            }

            // ---- Main lanes ----

            /// <summary>
            /// A lane along the main road from one station to another at its own t (or <paramref name="t"/>), in its way of travel. A lane
            /// on a crossing's ramp (a footpath near its lowered kerb, ADR 106 M1.9) lies as low as the ramp there; its stretch is cut where
            /// the lowering bends, the pieces with keys of their own (<see cref="OmsiPathKeys.CrossingPart"/>, along s), so each follows it.
            /// </summary>
            private void Through(Lane lane, string key, double from, double to, double? t = null)
            {
                if (to - from < 0.01)
                    return;
                var forward = lane.Direction != 1;
                var at = t ?? lane.X;
                var crossing = layout.Crossing;
                var lowered = crossing != null && crossing.Drop((crossing.LoweredFrom + crossing.LoweredTo) * 0.5, at) < -1e-6;
                var stations = new List<double> { from };
                if (lowered)
                    foreach (var bend in new[] { crossing.TransitionFrom, crossing.LoweredFrom, crossing.LoweredTo, crossing.TransitionTo })
                        if (bend > stations[stations.Count - 1] + MinimumPartMeters && bend < to - MinimumPartMeters)
                            stations.Add(bend);
                stations.Add(to);
                var parts = stations.Count - 1;
                for (var part = 0; part < parts; part++)
                {
                    var piece = MainPiece(stations[part], stations[part + 1], at, forward);
                    Emit(parts == 1 ? key : OmsiPathKeys.CrossingPart(key, part), piece, lane, lane.Direction == 2 ? 2 : 0, 0, along =>
                    {
                        piece.PointAt(along, out var x, out var y, out _);
                        if (!lowered)
                            return MainHeight(x, y, lane.Height);
                        frame.ToCurve(x, y, out var station, out var across);
                        return frame.SurfaceHeight(station, across) + lane.Height + crossing.Drop(station, across);
                    });
                }
            }

            /// <summary>
            /// A lane that runs on through the piece at <paramref name="t"/>: always cut at both corners (parts 0, 1, 2, named along s), whether
            /// turns leave or join it there or not, so its keys never change their stretch when turns are picked or dropped.
            /// </summary>
            private void CutLane(Lane lane, double t)
            {
                Through(lane, OmsiPathKeys.Lane(lane.Kind, 0, OmsiPathKeys.StartArm, lane.Index, BeforeCorners), 0.0, upCut, t);
                Through(lane, OmsiPathKeys.Lane(lane.Kind, 0, OmsiPathKeys.StartArm, lane.Index, BetweenCorners), upCut, downCut, t);
                Through(lane, OmsiPathKeys.Lane(lane.Kind, 0, OmsiPathKeys.StartArm, lane.Index, AfterCorners), downCut, length, t);
            }

            // ---- Lanes beside the carriageway on the mouth's side ----

            private void BesideLane(Lane lane)
            {
                var layer = LayerOf(mainLayers, lane.X);
                var shapes = new List<OmsiRoadPieceShape>();
                if (layer != null)
                    foreach (var shape in layout.Shapes)
                        if (shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.LayerIndex == layer.Index && shape.Part != OmsiRoadPieceShapePart.SetbackGap)
                            shapes.Add(shape);
                if (layer == null || shapes.Count == 0 || shapes.Exists(shape => shape.Part == OmsiRoadPieceShapePart.Whole))
                {
                    CutLane(lane, lane.X);
                    return;
                }
                var across = shapes.Find(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth);
                if (across != null)
                {
                    Across(lane, across.Shift ?? (station => 0.0));
                    return;
                }
                Corner(lane, layer, shapes.Find(shape => shape.Upstream == true), true);
                Corner(lane, layer, shapes.Find(shape => shape.Upstream == false), false);
            }

            private string Describe(Lane lane)
            {
                return (lane.Kind == 1 ? "The footpath " : "The path ") + lane.Index.ToString(CultureInfo.InvariantCulture) + " of the main road";
            }

            /// <summary>A lane whose layer goes round one corner or ends there; <paramref name="shape"/> is the layer's part at that corner.</summary>
            private void Corner(Lane lane, OmsiCrossSectionLayer layer, OmsiRoadPieceShape shape, bool up)
            {
                var side = up ? "upstream" : "downstream";
                var mainKey = OmsiPathKeys.Lane(lane.Kind, 0, OmsiPathKeys.StartArm, lane.Index, up ? BeforeCorner : AfterCorner);
                if (shape == null)
                {
                    Warnings.Add(Describe(lane) + " is left out at the " + side + " corner, as its layer is.");
                    return;
                }
                if (shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.Parallel != null)
                {
                    var partnerLayer = sideLayers.Layers.Find(candidate => candidate.Index == shape.PartnerLayerIndex);
                    Lane? partner = null;
                    if (partnerLayer != null)
                    {
                        var middle = (partnerLayer.Left + partnerLayer.Right) * 0.5;
                        foreach (var candidate in sideLanes)
                            if (candidate.Kind == lane.Kind && LayerOf(sideLayers, candidate.X, partnerLayer.Index) != null &&
                                (!partner.HasValue || Math.Abs(candidate.X - middle) < Math.Abs(partner.Value.X - middle)))
                                partner = candidate;
                    }
                    var sideT = partner.HasValue ? partner.Value.X : partnerLayer != null ? (partnerLayer.Left + partnerLayer.Right) * 0.5 : lane.X;
                    var line = shape.Parallel(lane.X, sideT, lane.Height, partner.HasValue ? partner.Value.Height : lane.Height);
                    if (line.Points.Count < 2)
                        return;
                    var station = line.Points[0].S;
                    if (up)
                        Through(lane, mainKey, 0.0, station);
                    else
                        Through(lane, mainKey, station, length);
                    if (!partner.HasValue)
                    {
                        Warnings.Add(Describe(lane) + " ends at the " + side + " corner: the side road has no such path in its " +
                                     OmsiCrossSectionLayers.Word(layer.Kind) + " there.");
                        return;
                    }
                    RoundCorner(lane, partner.Value, line, up);
                    return;
                }
                // The layer ends at the corner: the lane ends where it meets the layer's end.
                var end = Meet(shape.Points, lane.X, up);
                if (!end.HasValue)
                {
                    Warnings.Add(Describe(lane) + " is left out at the " + side + " corner: it does not meet its layer's end.");
                    return;
                }
                if (up)
                    Through(lane, mainKey, 0.0, end.Value);
                else
                    Through(lane, mainKey, end.Value, length);
                Warnings.Add(Describe(lane) + " ends at the " + side + " corner, as its " + OmsiCrossSectionLayers.Word(layer.Kind) + " does.");
            }

            /// <summary>The station where the line at t leaves the ring towards the mouth: the largest s for the upstream part, the smallest downstream.</summary>
            private static double? Meet(List<OmsiPiecePoint> ring, double t, bool up)
            {
                double? found = null;
                for (var index = 0; index < ring.Count; index++)
                {
                    var a = ring[index];
                    var b = ring[(index + 1) % ring.Count];
                    if ((a.T - t) * (b.T - t) > 0.0 || Math.Abs(a.T - b.T) < 1e-12)
                        continue;
                    var share = (t - a.T) / (b.T - a.T);
                    var station = a.S + (b.S - a.S) * share;
                    if (!found.HasValue || (up ? station > found.Value : station < found.Value))
                        found = station;
                }
                return found;
            }

            /// <summary>The path round a corner from the main lane to the side road's lane at the arm's start, in <see cref="CornerPieces"/> straight pieces.</summary>
            private void RoundCorner(Lane lane, Lane partner, OmsiRoadPieceParallelLine line, bool up)
            {
                var points = line.Points;
                var lengths = new double[points.Count];
                for (var index = 1; index < points.Count; index++)
                    lengths[index] = lengths[index - 1] + Math.Sqrt(Square(points[index].X - points[index - 1].X) + Square(points[index].Y - points[index - 1].Y));
                var total = lengths[points.Count - 1];
                if (total < 0.01)
                    return;
                var nodes = new List<OmsiPiecePoint>();
                for (var node = 0; node <= CornerPieces; node++)
                    nodes.Add(Along(points, lengths, total * node / CornerPieces));
                // Straight chords between points evenly along the line: a few degrees at each joint, no wobble on the corner's straight parts.
                var pieces = new List<OmsiSplinePiece>();
                var heights = new List<double>();
                for (var node = 0; node < CornerPieces; node++)
                {
                    pieces.Add(Chord(nodes[node].X, nodes[node].Y, nodes[node + 1].X, nodes[node + 1].Y));
                    heights.Add(nodes[node].H);
                }
                heights.Add(nodes[CornerPieces].H);
                // Travel goes from the arm onto the main road at the upstream corner for lanes against s, at the downstream one for lanes along it.
                var reverse = up ? lane.Direction == 1 : lane.Direction == 0;
                if (reverse)
                {
                    pieces.Reverse();
                    for (var index = 0; index < pieces.Count; index++)
                        pieces[index] = Reversed(pieces[index]);
                    heights.Reverse();
                }
                var direction = lane.Direction == 2 ? 2 : 0;
                for (var index = 0; index < pieces.Count; index++)
                {
                    var piece = pieces[index];
                    double from = heights[index], to = heights[index + 1];
                    var key = up
                        ? OmsiPathKeys.Turn(lane.Kind, 0, OmsiPathKeys.StartArm, lane.Index, OmsiPathKeys.MouthArm, partner.Index, reverse ? CornerPieces - 1 - index : index)
                        : OmsiPathKeys.Turn(lane.Kind, 0, OmsiPathKeys.MouthArm, partner.Index, OmsiPathKeys.EndArm, lane.Index, reverse ? CornerPieces - 1 - index : index);
                    Emit(key, piece, lane, direction, 0, along => from + (to - from) * (piece.LengthMeters > 1e-9 ? along / piece.LengthMeters : 0.0));
                }
            }

            private static OmsiPiecePoint Along(List<OmsiPiecePoint> points, double[] lengths, double distance)
            {
                for (var index = 1; index < points.Count; index++)
                    if (lengths[index] >= distance - 1e-9 || index == points.Count - 1)
                    {
                        var span = lengths[index] - lengths[index - 1];
                        var share = span > 1e-12 ? Math.Max(0.0, Math.Min(1.0, (distance - lengths[index - 1]) / span)) : 1.0;
                        var a = points[index - 1];
                        var b = points[index];
                        return new OmsiPiecePoint(a.S + (b.S - a.S) * share, a.T + (b.T - a.T) * share, a.X + (b.X - a.X) * share, a.Y + (b.Y - a.Y) * share,
                            a.H + (b.H - a.H) * share);
                    }
                return points[points.Count - 1];
            }

            private static double Square(double value) => value * value;

            private static OmsiSplinePiece Chord(double fromX, double fromY, double toX, double toY)
            {
                return new OmsiSplinePiece
                {
                    StartX = fromX, StartY = fromY, HeadingDegrees = OmsiRoadPlanner.ChordHeading(fromX, fromY, toX, toY),
                    LengthMeters = Math.Sqrt(Square(toX - fromX) + Square(toY - fromY))
                };
            }

            /// <summary>
            /// A lane whose layer runs across the mouth: without a setback cut at the corners like a main lane; with one in fixed parts, arcs
            /// before, between and after the setback's S-bends and <see cref="BendPieces"/> straight pieces through each bend.
            /// </summary>
            private void Across(Lane lane, Func<double, double> shift)
            {
                // Runs of constant shift are arcs along the road; between them the shift changes in an S, laid as a few straight pieces.
                const double sample = 0.25;
                var count = Math.Max(1, OmsiRoadPieceLayout.StepCount(length / sample));
                var runs = new List<double[]>(); // from, to, constant (1) or bend (0)
                var runStart = 0.0;
                var previous = shift(0.0);
                var constant = true;
                for (var index = 1; index <= count; index++)
                {
                    var station = length * index / count;
                    var value = shift(station);
                    var same = Math.Abs(value - previous) < 1e-6;
                    if (same != constant)
                    {
                        var at = length * (index - 1) / count;
                        if (at - runStart > 1e-6)
                            runs.Add(new[] { runStart, at, constant ? 1.0 : 0.0 });
                        runStart = at;
                        constant = same;
                    }
                    previous = value;
                }
                runs.Add(new[] { runStart, length, constant ? 1.0 : 0.0 });
                if (runs.Count == 1 && runs[0][2] > 0.5)
                {
                    CutLane(lane, lane.X + shift(length * 0.5));
                    return;
                }
                // Each run gets its fixed part: a bend before the mouth's middle is the upstream one, after it the downstream one.
                int upBends = 0, downBends = 0, firstBend = -1, lastBend = -1;
                for (var index = 0; index < runs.Count; index++)
                    if (runs[index][2] < 0.5)
                    {
                        if (Upstream(runs[index]))
                            upBends++;
                        else
                            downBends++;
                        if (firstBend < 0)
                            firstBend = index;
                        lastBend = index;
                    }
                var regular = upBends <= 1 && downBends <= 1;
                if (!regular)
                    Warnings.Add(Describe(lane) + " moves out and back more than once across the mouth; its parts are counted afresh each time.");
                var forward = lane.Direction != 1;
                var direction = lane.Direction == 2 ? 2 : 0;
                var all = new List<KeyValuePair<int, OmsiSplinePiece>>();
                for (var index = 0; index < runs.Count; index++)
                {
                    double from = runs[index][0], to = runs[index][1];
                    var bend = runs[index][2] < 0.5;
                    // An irregular setback numbers its parts by how many runs there are, so no key keeps a stretch that changed.
                    var part = !regular ? 100 * runs.Count + all.Count
                        : bend ? (Upstream(runs[index]) ? UpstreamBend : DownstreamBend)
                        : index < firstBend ? BeforeBend : index > lastBend ? AfterBend : BetweenBends;
                    if (!bend)
                    {
                        all.Add(new KeyValuePair<int, OmsiSplinePiece>(part, MainPiece(from, to, lane.X + shift((from + to) * 0.5), true)));
                        continue;
                    }
                    MainPoint(from, lane.X + shift(from), out var x, out var y);
                    for (var piece = 1; piece <= BendPieces; piece++)
                    {
                        var station = from + (to - from) * piece / BendPieces;
                        MainPoint(station, lane.X + shift(station), out var nextX, out var nextY);
                        all.Add(new KeyValuePair<int, OmsiSplinePiece>(regular ? part + piece - 1 : 100 * runs.Count + all.Count, Chord(x, y, nextX, nextY)));
                        x = nextX;
                        y = nextY;
                    }
                }
                if (!forward)
                {
                    all.Reverse();
                    for (var index = 0; index < all.Count; index++)
                        all[index] = new KeyValuePair<int, OmsiSplinePiece>(all[index].Key, Reversed(all[index].Value));
                }
                foreach (var item in all)
                {
                    var piece = item.Value;
                    Emit(OmsiPathKeys.Lane(lane.Kind, 0, OmsiPathKeys.StartArm, lane.Index, item.Key), piece, lane, direction, 0, along =>
                    {
                        piece.PointAt(along, out var px, out var py, out _);
                        return MainHeight(px, py, lane.Height);
                    });
                }
            }

            private bool Upstream(double[] run)
            {
                return (run[0] + run[1]) * 0.5 < frame.MouthStation;
            }

            // ---- Arm ----

            /// <summary>
            /// A lane of the side road from the arm's start to the port; parts: always 0 before the ramp, 1 and 2 the ramp's halves, however
            /// short the ramp is (a part is at least <see cref="MinimumPartMeters"/> long), so a rule keeps its part when the ramp changes.
            /// </summary>
            private void ArmLane(Lane lane)
            {
                // Always the same three parts, so a corner or setback change never turns a part into another key (a rule on the lane keeps its
                // part). A part is at least MinimumPartMeters long; the cuts keep that when the ramp starts at the arm's start or ends at its end.
                var span = armEnd - armStart;
                var minimum = Math.Min(MinimumPartMeters, Math.Max(span, 0.0) / 3.0);
                var firstCut = Math.Max(armStart + minimum, Math.Min(rampStart, armEnd - 2.0 * minimum));
                var secondCut = Math.Max(firstCut + minimum, Math.Min((firstCut + armEnd) * 0.5, armEnd - minimum));
                var stations = new List<KeyValuePair<double, int>>
                {
                    new KeyValuePair<double, int>(armStart, BeforeRamp),
                    new KeyValuePair<double, int>(firstCut, RampFirstHalf),
                    new KeyValuePair<double, int>(secondCut, RampSecondHalf),
                    new KeyValuePair<double, int>(armEnd, -1)
                };
                var inbound = lane.Direction == 1;
                for (var index = 0; index + 1 < stations.Count; index++)
                {
                    double from = stations[index].Key, to = stations[index + 1].Key;
                    var start = inbound ? to : from;
                    ArmPoint(start, lane.X, out var x, out var y);
                    var piece = new OmsiSplinePiece { StartX = x, StartY = y, HeadingDegrees = armHeading + (inbound ? 180.0 : 0.0), LengthMeters = to - from };
                    Emit(OmsiPathKeys.Lane(lane.Kind, 0, OmsiPathKeys.MouthArm, lane.Index, stations[index].Value), piece, lane, lane.Direction == 2 ? 2 : 0, 0, along =>
                    {
                        piece.PointAt(along, out var px, out var py, out _);
                        return ArmHeight(px, py, lane.Height);
                    });
                }
            }

            // ---- Turns ----

            private bool RaisedMedianBetween(double first, double second)
            {
                double low = Math.Min(first, second), high = Math.Max(first, second);
                foreach (var layer in mainLayers.Layers)
                {
                    if (layer.Kind != OmsiLayerKind.Median || layer.Height <= layout.MainRoadHeight + OmsiCrossSectionLayers.KerbRise - 1e-9)
                        continue;
                    double left = Math.Min(layer.Left, layer.Right), right = Math.Max(layer.Left, layer.Right);
                    if (right > low + 1e-6 && left < high - 1e-6)
                        return true;
                }
                return false;
            }

            private void PlanTurns(List<Action> turns)
            {
                var mainVehicles = mainLanes.FindAll(lane => lane.Kind == 0 && OnMainCarriageway(lane.X));
                var sideVehicles = sideLanes.FindAll(lane => lane.Kind == 0 && OnSideCarriageway(lane.X));
                var blocked = new List<string>();
                var bothWays = false;
                foreach (var main in mainVehicles)
                {
                    if (main.Direction == 2)
                    {
                        bothWays = true;
                        continue;
                    }
                    var forward = main.Direction == 0;
                    var median = RaisedMedianBetween(main.X, frame.OriginT);
                    foreach (var side in sideVehicles)
                    {
                        // Leaving the main road into the side road.
                        if (side.Direction != 1)
                        {
                            var fromArm = forward ? OmsiPathKeys.StartArm : OmsiPathKeys.EndArm;
                            var way = OmsiLaneConnections.Key(fromArm, main.Index, OmsiPathKeys.MouthArm, side.Index);
                            if (connections == null || connections.Contains(way))
                            {
                                if (median)
                                    blocked.Add(way);
                                else
                                {
                                    var m = main;
                                    var s = side;
                                    turns.Add(() => Exit(m, s, fromArm, way));
                                }
                            }
                        }
                        // Coming out of the side road onto the main road.
                        if (side.Direction != 0)
                        {
                            var toArm = forward ? OmsiPathKeys.EndArm : OmsiPathKeys.StartArm;
                            var way = OmsiLaneConnections.Key(OmsiPathKeys.MouthArm, side.Index, toArm, main.Index);
                            if (connections == null || connections.Contains(way))
                            {
                                if (median)
                                    blocked.Add(way);
                                else
                                {
                                    var m = main;
                                    var s = side;
                                    turns.Add(() => Entry(s, m, toArm, way));
                                }
                            }
                        }
                    }
                }
                if (bothWays)
                    Warnings.Add("Lanes of the main road used both ways get no turns into or out of the side road.");
                if (blocked.Count > 0)
                    Warnings.Add("No turns across the main road's raised median: " + string.Join(", ", blocked) + ".");
            }

            private static int Blinker(double startHeading, double endHeading)
            {
                var turn = OmsiRoadPlanner.Normalize(endHeading - startHeading);
                return Math.Abs(turn) < BlinkerDegrees ? 0 : turn > 0 ? 3 : 2;
            }

            private void Exit(Lane main, Lane side, int fromArm, string way)
            {
                var forward = main.Direction == 0;
                var station = forward ? upCut : downCut;
                MainPoint(station, main.X, out var startX, out var startY);
                var startHeading = HeadingAt(station) + (forward ? 0.0 : 180.0);
                ArmPoint(armStart, side.X, out var endX, out var endY);
                Turn(main, side, startX, startY, startHeading, endX, endY, armHeading, frame.SurfaceHeight(station, main.X) + main.Height,
                    ArmHeight(endX, endY, side.Height), k => OmsiPathKeys.Turn(0, 0, fromArm, main.Index, OmsiPathKeys.MouthArm, side.Index, k), way);
            }

            private void Entry(Lane side, Lane main, int toArm, string way)
            {
                var forward = main.Direction == 0;
                var station = forward ? downCut : upCut;
                ArmPoint(armStart, side.X, out var startX, out var startY);
                MainPoint(station, main.X, out var endX, out var endY);
                var endHeading = HeadingAt(station) + (forward ? 0.0 : 180.0);
                Turn(main, side, startX, startY, armHeading + 180.0, endX, endY, endHeading, ArmHeight(startX, startY, side.Height),
                    frame.SurfaceHeight(station, main.X) + main.Height, k => OmsiPathKeys.Turn(0, 0, OmsiPathKeys.MouthArm, side.Index, toArm, main.Index, k), way);
            }

            private void Turn(Lane main, Lane side, double startX, double startY, double startHeading, double endX, double endY, double endHeading,
                double startHeight, double endHeight, Func<int, string> keyOf, string way)
            {
                var arcs = TwoArcs(startX, startY, startHeading, endX, endY, endHeading);
                var total = 0.0;
                foreach (var arc in arcs)
                    total += arc.LengthMeters;
                var chord = Math.Sqrt(Square(endX - startX) + Square(endY - startY));
                if (total > 3.0 * chord + 5.0)
                {
                    Warnings.Add("The turn " + way + " would loop (" + total.ToString("0.0", CultureInfo.InvariantCulture) + " m for " +
                                 chord.ToString("0.0", CultureInfo.InvariantCulture) + " m); it is not made.");
                    return;
                }
                var lane = new Lane { Index = main.Index, Kind = 0, Width = main.Width, Height = main.Height, Direction = 0 };
                // Over a crossing each arc is cut at its lines. The pieces get keys of their own (k.c0, k.c1 …): an arc cut now names
                // another stretch than its uncut key did, so that key is gone rather than kept for a part of it.
                var pieces = new List<OmsiSplinePiece>();
                var keys = new List<string>();
                for (var index = 0; index < arcs.Count; index++)
                {
                    var parts = layout.Crossing != null ? SplitAtCrossing(arcs[index], layout.Crossing) : new List<OmsiSplinePiece> { arcs[index] };
                    for (var part = 0; part < parts.Count; part++)
                    {
                        pieces.Add(parts[part]);
                        keys.Add(parts.Count == 1 ? keyOf(index) : OmsiPathKeys.CrossingPart(keyOf(index), part));
                    }
                }
                EmitChain(pieces, piece => keys[piece], lane, 0, Blinker(startHeading, endHeading), (x, y) => TurnHeight(x, y, main.Height, side.Height), startHeight,
                    endHeight, way);
            }

            /// <summary>Pieces shorter than this are not split off at a crossing's lines.</summary>
            private const double CrossingSplitMinimum = 0.2;

            /// <summary>
            /// An arc of a turn cut where it crosses the lines along which a crossing's surface bends (its kerb, the top of its ramp, its outer
            /// edge, the end of the ramp beyond it), so each path runs over one even part and lies on the surface (ADR 106, M1.9).
            /// </summary>
            private List<OmsiSplinePiece> SplitAtCrossing(OmsiSplinePiece arc, OmsiRoadPieceCrossing crossing)
            {
                var sign = crossing.Sigma;
                var inner = sign * crossing.InnerT;
                var outer = sign * crossing.OuterT;
                var lines = new[] { inner, inner + crossing.RampWidth, outer, outer + crossing.OuterRampWidth };
                double U(OmsiSplinePiece piece, double along)
                {
                    piece.PointAt(along, out var x, out var y, out _);
                    frame.ToCurve(x, y, out _, out var t);
                    return sign * t;
                }
                var result = new List<OmsiSplinePiece>();
                var cuts = new List<double>();
                const double probe = 0.05;
                var count = Math.Max(1, (int)Math.Ceiling(arc.LengthMeters / probe));
                var previous = U(arc, 0.0);
                for (var index = 1; index <= count; index++)
                {
                    var along = arc.LengthMeters * index / count;
                    var current = U(arc, along);
                    foreach (var line in lines)
                    {
                        if ((previous - line) * (current - line) > 0.0 || Math.Abs(previous - current) < 1e-12)
                            continue;
                        double low = arc.LengthMeters * (index - 1) / count, high = along;
                        for (var step = 0; step < 30; step++)
                        {
                            var middle = (low + high) * 0.5;
                            if ((U(arc, low) - line) * (U(arc, middle) - line) <= 0.0)
                                high = middle;
                            else
                                low = middle;
                        }
                        var cut = (low + high) * 0.5;
                        if (cut > CrossingSplitMinimum && cut < arc.LengthMeters - CrossingSplitMinimum &&
                            (cuts.Count == 0 || cut - cuts[cuts.Count - 1] > CrossingSplitMinimum))
                            cuts.Add(cut);
                    }
                    previous = current;
                }
                cuts.Sort();
                var start = 0.0;
                var piece = arc;
                foreach (var cut in cuts)
                {
                    if (cut - start < CrossingSplitMinimum)
                        continue;
                    piece.PointAt(cut - start, out var x, out var y, out _);
                    var first = new OmsiSplinePiece
                    {
                        StartX = piece.StartX, StartY = piece.StartY, HeadingDegrees = piece.HeadingDegrees, RadiusMeters = piece.RadiusMeters, LengthMeters = cut - start
                    };
                    result.Add(first);
                    piece = new OmsiSplinePiece
                    {
                        StartX = x, StartY = y, HeadingDegrees = OmsiRoadPlanner.EndHeading(first), RadiusMeters = arc.RadiusMeters, LengthMeters = arc.LengthMeters - cut
                    };
                    start = cut;
                }
                result.Add(piece);
                return result;
            }
        }
    }
}
