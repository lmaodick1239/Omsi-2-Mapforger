using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// A point of a road piece (ADR 106, M1): curve coordinates of the main road (<see cref="S"/> metres from the piece's start,
    /// <see cref="T"/> metres right of its centre line), piece-local plan coordinates (<see cref="X"/> right, <see cref="Y"/> forward,
    /// both from the mouth point) and the height <see cref="H"/> over <see cref="OmsiRoadPieceFrame.OriginHeight"/>.
    /// </summary>
    public struct OmsiPiecePoint
    {
        public readonly double S, T, X, Y, H;

        public OmsiPiecePoint(double s, double t, double x, double y, double h)
        {
            S = s;
            T = t;
            X = x;
            Y = y;
            H = h;
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "(s {0:0.###}, t {1:0.###} | x {2:0.###}, y {3:0.###}, h {4:0.###})", S, T, X, Y, H);
        }
    }

    /// <summary>
    /// The frame of a road piece: maps curve coordinates (s, t) of the main road to piece-local plan coordinates and heights.
    /// The origin is the mouth point, where the side road's axis leaves the main carriageway's edge at the mouth's station; y points
    /// along the main road there, x to its right, heights are over <see cref="OriginHeight"/>. Curvature, gradient and cant are those
    /// of the main spline (<see cref="OmsiSplineRecord.SurfaceHeightAt"/>), so the piece's ends match the spline exactly.
    /// </summary>
    public sealed class OmsiRoadPieceFrame
    {
        internal OmsiRoadPieceFrame(OmsiSplineRecord spline, double startDistance, double length, double mouthStation, double originT, double halfCantWidth)
        {
            Spline = spline;
            StartDistance = startDistance;
            Length = length;
            MouthStation = mouthStation;
            OriginT = originT;
            HalfCantWidth = halfCantWidth;
            Radius = Math.Abs(spline.RadiusMeters) <= 0.001 ? 0.0 : spline.RadiusMeters;
            OmsiMapGeometry.GetLocalFrameAt(spline, startDistance + mouthStation, out var centre, out var heading);
            OriginHeadingRadians = heading;
            OriginTileX = centre.X + Math.Cos(heading) * originT;
            OriginTileY = centre.Y - Math.Sin(heading) * originT;
            OriginHeight = spline.SurfaceHeightAt(startDistance + mouthStation, originT, halfCantWidth);
        }

        public OmsiSplineRecord Spline { get; }

        /// <summary>Distance along the main spline where the piece starts (s = 0).</summary>
        public double StartDistance { get; }

        public double Length { get; }

        /// <summary>The mouth's station s from the piece's start.</summary>
        public double MouthStation { get; }

        /// <summary>The t of the origin: the main carriageway's edge on the mouth's side.</summary>
        public double OriginT { get; }

        public double HalfCantWidth { get; }

        /// <summary>Signed radius of the main road, 0 when straight; positive turns right.</summary>
        public double Radius { get; }

        /// <summary>Tile-local position of the origin (metres) and the main road's heading there (radians, clockwise from north).</summary>
        public double OriginTileX { get; }

        public double OriginTileY { get; }
        public double OriginHeadingRadians { get; }

        /// <summary>Absolute height of the main road's surface at the origin, before profile heights.</summary>
        public double OriginHeight { get; }

        public void ToLocal(double s, double t, out double x, out double y)
        {
            var along = s - MouthStation;
            double planX, planY;
            if (Radius == 0.0)
            {
                planX = t;
                planY = along;
            }
            else
            {
                var angle = along / Radius;
                planX = Radius - (Radius - t) * Math.Cos(angle);
                planY = (Radius - t) * Math.Sin(angle);
            }
            x = planX - OriginT;
            y = planY;
        }

        public void ToCurve(double x, double y, out double s, out double t)
        {
            var planX = x + OriginT;
            if (Radius == 0.0)
            {
                s = y + MouthStation;
                t = planX;
                return;
            }
            var sign = Math.Sign(Radius);
            double vx = planX - Radius, vy = y;
            var rho = sign * Math.Sqrt(vx * vx + vy * vy);
            var angle = Math.Atan2(sign * vy, -sign * vx);
            s = Radius * angle + MouthStation;
            t = Radius - rho;
        }

        /// <summary>The main road's surface height at (s, t) over <see cref="OriginHeight"/>, before profile heights.</summary>
        public double SurfaceHeight(double s, double t)
        {
            return Spline.SurfaceHeightAt(StartDistance + s, t, HalfCantWidth) - OriginHeight;
        }

        /// <summary>Tile-local plan position of a piece-local point.</summary>
        public void ToTile(double x, double y, out double tileX, out double tileY)
        {
            double sin = Math.Sin(OriginHeadingRadians), cos = Math.Cos(OriginHeadingRadians);
            tileX = OriginTileX + x * cos + y * sin;
            tileY = OriginTileY - x * sin + y * cos;
        }
    }

    public enum OmsiRoadPieceShapeRole
    {
        /// <summary>A layer of the main road, whole or one part of it at a mouth.</summary>
        MainLayer,

        /// <summary>The carriageway area of the mouth between the main carriageway's edge, the corners and the arm's start.</summary>
        MouthSurface,

        /// <summary>A layer of the side road along the arm, from the arm's start to the port.</summary>
        ArmLayer
    }

    /// <summary>Which part of a main road layer a shape is.</summary>
    public enum OmsiRoadPieceShapePart
    {
        /// <summary>The whole layer over the piece's length.</summary>
        Whole,

        /// <summary>Before the mouth, up to where the layer meets the upstream corner.</summary>
        BeforeMouth,

        /// <summary>Across the mouth (<see cref="OmsiLayerBehaviour.ContinuesAcross"/>).</summary>
        AcrossMouth,

        /// <summary>After the mouth, from where the layer meets the downstream corner.</summary>
        AfterMouth,

        /// <summary>Running along the main road, round the corner and into the arm up to the arm's start.</summary>
        RoundCorner,

        /// <summary>
        /// Beside the mouth, the room a layer set back across the mouth leaves behind it (<see cref="OmsiLayerBehaviour.ContinuesAcross"/>
        /// with setback): filled with the layer next to it on the carriageway's side, whose index and kind the shape carries.
        /// </summary>
        SetbackGap
    }

    /// <summary>A line parallel to a corner's kerb line (<see cref="OmsiRoadPieceShape.Parallel"/>).</summary>
    public sealed class OmsiRoadPieceParallelLine
    {
        /// <summary>
        /// From the corner's start on the main road (at a taper from where the part's outer edge leaves it, see <see cref="KerbStart"/>) to
        /// the arm's start, with heights.
        /// </summary>
        public List<OmsiPiecePoint> Points { get; } = new List<OmsiPiecePoint>();

        /// <summary>For each point, how far along the kerb line it lies: 0 at the corner's start (less before it), 1 at the arm's start.</summary>
        public List<double> Shares { get; } = new List<double>();

        /// <summary>The kerb line's length from the corner's start to the arm's start, in metres.</summary>
        public double KerbLength { get; internal set; }

        /// <summary>
        /// The corner's start (share 0) as a station of the piece where the line begins before it: at a taper, whose lines all begin where
        /// the part's outer edge leaves the main road (its mitre), their points before the start (that lead point, a line's own mitre) with
        /// a negative share, the station from the start over <see cref="KerbLength"/>. Null when the line begins at the start.
        /// </summary>
        public double? KerbStart { get; internal set; }
    }

    /// <summary>One area (or, for a layer without width such as a kerb, one line) of the piece's plan.</summary>
    public sealed class OmsiRoadPieceShape
    {
        public OmsiRoadPieceShapeRole Role { get; internal set; }
        public OmsiRoadPieceShapePart Part { get; internal set; }
        public OmsiLayerKind Kind { get; internal set; }

        /// <summary>The layer's index in its profile (main or side); -1 for the mouth surface.</summary>
        public int LayerIndex { get; internal set; } = -1;

        /// <summary>The behaviour the shape was built with; null for whole layers, arm layers and the mouth surface.</summary>
        public OmsiLayerBehaviour? Behaviour { get; internal set; }

        /// <summary>The corner the shape belongs to: true upstream, false downstream, null for none or both.</summary>
        public bool? Upstream { get; internal set; }

        /// <summary>
        /// For a part across the mouth: true when it keeps its raised height (a sidewalk), false when it lies at the carriageway's
        /// height as a crossing (a cycle path).
        /// </summary>
        public bool Raised { get; internal set; }

        /// <summary>A kerb round a flat corner: lowered to a lip.</summary>
        public bool Lowered { get; internal set; }

        /// <summary>True for a layer without width: <see cref="Points"/> is an open line, not a ring.</summary>
        public bool IsLine { get; internal set; }

        /// <summary>The ring, counter-clockwise in piece-local plan coordinates, without the first point repeated; or the line.</summary>
        public List<OmsiPiecePoint> Points { get; } = new List<OmsiPiecePoint>();

        /// <summary>For a part round a corner: the index of the side road's layer it turns into at the arm's start; -1 otherwise.</summary>
        public int PartnerLayerIndex { get; internal set; } = -1;

        /// <summary>
        /// For a part round a corner: the line parallel to the corner's kerb line that runs from the main road's profile position
        /// <c>mainT</c> (t as the main spline shows it) at the corner's start to the side road's profile position <c>sideT</c> (t as the side
        /// road shows it) at the arm's start, the way the part's own edges run; with heights blending from the main profile height
        /// <c>mainHeight</c> to the side profile height <c>sideHeight</c> as the part's edges do. Arguments (mainT, sideT, mainHeight,
        /// sideHeight). Null for other shapes.
        /// </summary>
        public Func<double, double, double, double, OmsiRoadPieceParallelLine> Parallel { get; internal set; }

        /// <summary>
        /// For the parts of a layer running across the mouth (<see cref="OmsiLayerBehaviour.ContinuesAcross"/>): how far the layer is moved away
        /// from the main road's centre at a station s, in metres of t as the main spline shows it (negative on the left); 0 without setback.
        /// Paths in the layer follow it (M1 step 6). Null for other shapes.
        /// </summary>
        public Func<double, double> Shift { get; internal set; }

        public override string ToString()
        {
            return Role + " " + OmsiCrossSectionLayers.Word(Kind) + " " + LayerIndex.ToString(CultureInfo.InvariantCulture) + " " + Part +
                   (Upstream.HasValue ? Upstream.Value ? " up" : " down" : string.Empty);
        }
    }

    /// <summary>One corner of the mouth as built.</summary>
    public sealed class OmsiRoadPieceCornerLayout
    {
        public bool Upstream { get; internal set; }

        /// <summary>The angle between main road and side road inside the corner, in degrees.</summary>
        public double InteriorAngleDegrees { get; internal set; }

        public double Radius { get; internal set; }

        /// <summary>The flare as built: how much further along the main road the corner starts than a plain radius would.</summary>
        public double Flare { get; internal set; }

        /// <summary>Radius of the flare's first arc (the basket curve); equal to <see cref="Radius"/> without flare and for a taper.</summary>
        public double FlareRadius { get; internal set; }

        /// <summary>A taper's kink off the main edge into its straight widening, in degrees; 0 for kerbed and flat corners.</summary>
        public double KinkDegrees { get; internal set; }

        /// <summary>The kind as built: auto taper for acute corners, flat where the side road has no kerb.</summary>
        public OmsiRoadPieceCornerKind Kind { get; internal set; }

        /// <summary>Station s where the corner leaves the main carriageway's edge.</summary>
        public double MainStation { get; internal set; }

        /// <summary>Distance along the arm's axis from the mouth point where the corner meets the side carriageway's edge.</summary>
        public double ArmDistance { get; internal set; }

        /// <summary>The corner's kerb line from the main carriageway's edge to the side carriageway's edge, with heights of the carriageway.</summary>
        public List<OmsiPiecePoint> Curve { get; } = new List<OmsiPiecePoint>();

        /// <summary>Plan headings in radians (math angle in piece-local x, y) at <see cref="Curve"/>'s points.</summary>
        public List<double> Headings { get; } = new List<double>();
    }

    /// <summary>The side road's arm from the mouth point to the port where the side spline starts.</summary>
    public sealed class OmsiRoadPieceArmLayout
    {
        public double AngleDegrees { get; internal set; }

        /// <summary>Distance along the axis from the mouth point to the port.</summary>
        public double Length { get; internal set; }

        /// <summary>Distance along the axis where the side road's own layers begin (the corners end there).</summary>
        public double Start { get; internal set; }

        /// <summary>Distance along the axis where the height ramp to the side road begins.</summary>
        public double RampStart { get; internal set; }

        /// <summary>Unit direction of the axis in piece-local plan coordinates.</summary>
        public double DirectionX { get; internal set; }

        public double DirectionY { get; internal set; }

        /// <summary>The port: the side spline's start on the arm's axis, with its height.</summary>
        public OmsiPiecePoint Port { get; internal set; }

        /// <summary>Tile-local position, absolute height and heading (radians, clockwise from north) the side spline starts with.</summary>
        public double PortTileX { get; internal set; }

        public double PortTileY { get; internal set; }
        public double PortHeight { get; internal set; }
        public double PortHeadingRadians { get; internal set; }

        /// <summary>The side profile's layer edges across the port, from the side road's left to its right, at their profile heights.</summary>
        public List<OmsiPiecePoint> PortSection { get; } = new List<OmsiPiecePoint>();

        /// <summary>Gradient and cant in percent the side spline starts with at the port: its own, or without one those of the main road's surface there.</summary>
        public double PortGradientPercent { get; internal set; }

        public double PortCantPercent { get; internal set; }

        /// <summary>The side road's height at the port less the main road's surface at the mouth point (0 without a side spline).</summary>
        public double HeightDifference { get; internal set; }

        /// <summary>The mean gradient of the ramp over the arm in percent.</summary>
        public double RampGradientPercent { get; internal set; }
    }

    /// <summary>
    /// A raised layer of the main road (a sidewalk) running across the mouth at its own level, as a German Gehwegüberfahrt (ADR 106,
    /// M1.9): the kerb before it runs on across the mouth, lowered to <see cref="LoweredRise"/> over the carriageway between where it
    /// meets the corners' kerb lines, and comes up to its full height over <see cref="TransitionLength"/> before and after (transition
    /// stones). The layer ramps from the lowered kerb's top to its own level over <see cref="RampWidth"/> along its inner edge; beyond
    /// it the mouth ramps down from its level to the mouth's base level at 1 in 10 (<see cref="OuterRampWidth"/>), so neither side
    /// shows a wall and ports, arm and side road stay as they were.
    /// </summary>
    public sealed class OmsiRoadPieceCrossing
    {
        /// <summary>The visible upstand of the lowered kerb over the carriageway.</summary>
        public const double LoweredRise = OmsiCrossSectionLayers.KerbRise;

        /// <summary>Length along the main road over which the kerb comes up from lowered to full height, on either side.</summary>
        public const double TransitionLength = 1.0;

        /// <summary>The widest ramp from the lowered kerb up to the layer's level, and its share of a narrow layer's width.</summary>
        public const double MaximumRampWidth = 0.8;

        public const double RampShare = 0.4;

        public int LayerIndex { get; internal set; }
        public int KerbIndex { get; internal set; }

        /// <summary>1 when the mouth is on the right, -1 on the left.</summary>
        public double Sigma { get; internal set; }

        /// <summary>The layer's inner (kerb) and outer edge, in t as the main spline shows it.</summary>
        public double InnerT { get; internal set; }

        public double OuterT { get; internal set; }

        /// <summary>The layer's height over the main carriageway (the mouth's surface in front of the lowered kerb).</summary>
        public double Rise { get; internal set; }

        /// <summary>
        /// The layer's profile height over the main carriageway at t (as the main spline shows it, crossfall included); null: flat at
        /// <see cref="Rise"/>. <see cref="Drop"/> lowers from this height, so the lowered kerb's top lies at <see cref="LoweredRise"/> over the
        /// carriageway whatever the layer's crossfall.
        /// </summary>
        internal Func<double, double> ProfileRiseAt { get; set; }

        public double RampWidth { get; internal set; }

        /// <summary>
        /// The layer's height at its outer edge (as its profile strips draw it there, crossfall included) over the mouth's base level, and
        /// the width beyond that edge over which the mouth ramps down from it at 1 in 10 (0 where the mouth starts at the layer's level, a
        /// sidewalk next to the carriageway). The arm starts no nearer than the ramp's end, so arm, corners and side road never see it.
        /// </summary>
        public double OuterRise { get; internal set; }

        /// <summary>The layer's profile height over the mouth's base level at t (as the main spline shows it); null: flat at <see cref="OuterRise"/>.</summary>
        internal Func<double, double> RiseAt { get; set; }

        public double OuterRampWidth { get; internal set; }

        /// <summary>Piece stations between which the kerb is lowered: where it meets the upstream and the downstream corner's kerb line.</summary>
        public double LoweredFrom { get; internal set; }

        public double LoweredTo { get; internal set; }

        /// <summary>Piece stations where the transitions begin and end (the kerb's full height outside them).</summary>
        public double TransitionFrom { get; internal set; }

        public double TransitionTo { get; internal set; }

        /// <summary>How much of the lowering applies at a piece station: 1 between the meetings, 0 outside the transitions.</summary>
        public double Lowering(double s)
        {
            if (s >= LoweredFrom && s <= LoweredTo)
                return 1.0;
            if (s < LoweredFrom)
                return LoweredFrom - TransitionFrom > 1e-9 ? Math.Max(0.0, (s - TransitionFrom) / (LoweredFrom - TransitionFrom)) : 0.0;
            return TransitionTo - LoweredTo > 1e-9 ? Math.Max(0.0, (TransitionTo - s) / (TransitionTo - LoweredTo)) : 0.0;
        }

        /// <summary>
        /// How far the layer (and at its inner edge its kerb's top) lies below its own profile height (<see cref="ProfileRiseAt"/>) at piece
        /// station <paramref name="s"/> and <paramref name="t"/> (as the main spline shows it); 0 or negative, 0 off the layer. Where lowered,
        /// the top lies at <see cref="LoweredRise"/> over the carriageway at the kerb and rises in a straight line to the profile's height
        /// where the ramp ends, <see cref="RampWidth"/> further out.
        /// </summary>
        public double Drop(double s, double t)
        {
            double u = Sigma * t, inner = Sigma * InnerT, outer = Sigma * OuterT;
            if (u < inner - 1e-6 || u > outer + 1e-6)
                return 0.0;
            var lowering = Lowering(s);
            if (lowering <= 0.0)
                return 0.0;
            var share = RampWidth > 1e-9 ? Math.Max(0.0, Math.Min(1.0, (u - inner) / RampWidth)) : 1.0;
            // Past the ramp the layer lies at its own height.
            if (share >= 1.0)
                return 0.0;
            var rise = ProfileRiseAt?.Invoke(t) ?? Rise;
            var rampEnd = ProfileRiseAt?.Invoke(InnerT + Sigma * RampWidth) ?? Rise;
            var level = LoweredRise + (rampEnd - LoweredRise) * share;
            return lowering * Math.Min(0.0, level - rise);
        }

        /// <summary>
        /// How far the surface at piece station <paramref name="s"/> and <paramref name="t"/> lies above the mouth's base level
        /// (<see cref="OmsiRoadPieceLayout.BaseHeight"/>) because of the crossing: on it its level as lowered there, beyond it the ramp
        /// down to the base level over <see cref="OuterRampWidth"/>; 0 inside it.
        /// </summary>
        public double Above(double s, double t)
        {
            double u = Sigma * t, inner = Sigma * InnerT, outer = Sigma * OuterT;
            if (u < inner - 1e-6)
                return 0.0;
            if (u <= outer + 1e-6)
                return (RiseAt?.Invoke(t) ?? OuterRise) + Drop(s, t);
            return OuterRampWidth > 1e-9 ? OuterRise * Math.Max(0.0, 1.0 - (u - outer) / OuterRampWidth) : 0.0;
        }
    }

    /// <summary>
    /// The geometry of a road piece with one mouth (ADR 106, M1 step 4): the main road's layers in curve coordinates of the main
    /// spline, the corners (radius, flare, kind), each main layer's behaviour at the corners, the arm in the side road's cross-section
    /// and the mouth's carriageway outline with its triangulation. No meshes or texture coordinates (step 5). Problems are sentences in
    /// <see cref="Warnings"/> (built anyway) and <see cref="Errors"/> (not built); nothing is bent silently.
    /// </summary>
    public sealed class OmsiRoadPieceLayout
    {
        /// <summary>A height difference from this on between main and side road prevents the mouth (owner, 27.11.2026).</summary>
        public const double RefusedHeightDifference = 3.0;

        /// <summary>A height difference from this on is built with a warning.</summary>
        public const double WarnedHeightDifference = 0.5;

        /// <summary>Corners sharper than this start as a taper with a long flare (owner, 27.11.2026).</summary>
        public const double TaperBelowDegrees = 45.0;

        /// <summary>A taper's straight widening moves this many widths of the side carriageway away from the main edge over its flare.</summary>
        public const double TaperWideningWidths = 0.5;

        /// <summary>The auto taper's flare in widths of the side carriageway.</summary>
        public const double TaperFlareWidths = 3.0;

        /// <summary>
        /// The auto taper's flare is at most this long (owner, 19.12.2026): wide side roads at sharp angles otherwise reached 60 to over
        /// 100 m along the main road. A longer flare the user chose is kept.
        /// </summary>
        public const double TaperFlareMaximum = 15.0;

        /// <summary>The flare an acute corner gets on its own for a side carriageway of this width.</summary>
        public static double AutoTaperFlare(double sideCarriagewayWidth) => Math.Min(TaperFlareWidths * sideCarriagewayWidth, TaperFlareMaximum);

        /// <summary>The arm runs on this far past the farther corner (design, section 3).</summary>
        public const double ArmRest = 1.0;

        /// <summary>The steepest ramp the arm gets on its own, and above which a ramp is warned of: 1 in 10.</summary>
        public const double RampGradient = 0.10;

        /// <summary>Spacing of points along straight and gently curved edges.</summary>
        public const double Step = 1.0;

        /// <summary>Spacing of points along corners.</summary>
        public const double CornerStep = 0.25;

        /// <summary>The most points a single edge, band or arm gets; bounds every sampling loop whatever the input.</summary>
        public const int MaximumSteps = 20000;

        /// <summary>
        /// The number of steps to cover <paramref name="span"/> (in steps, rounded up), between 0 and <see cref="MaximumSteps"/>;
        /// NaN and negative spans give 0, so no cast can overflow and no loop can run away.
        /// </summary>
        public static int StepCount(double span)
        {
            if (double.IsNaN(span) || span <= 0.0)
                return 0;
            return span >= MaximumSteps ? MaximumSteps : (int)Math.Ceiling(span);
        }

        public OmsiRoadPieceFrame Frame { get; private set; }
        public List<OmsiRoadPieceShape> Shapes { get; } = new List<OmsiRoadPieceShape>();
        public List<OmsiRoadPieceCornerLayout> Corners { get; } = new List<OmsiRoadPieceCornerLayout>();
        public OmsiRoadPieceArmLayout Arm { get; private set; }
        public OmsiRoadPieceShape MouthSurface { get; private set; }

        /// <summary>Index triples into <see cref="MouthSurface"/>'s points, counter-clockwise.</summary>
        public List<int[]> MouthTriangles { get; } = new List<int[]>();

        public List<string> Warnings { get; } = new List<string>();
        public List<string> Errors { get; } = new List<string>();
        public bool IsBuilt => Errors.Count == 0;

        /// <summary>The profile height the mouth starts at: the main carriageway's, or the top of a raised layer running across beside it.</summary>
        public double BaseHeight { get; private set; }

        /// <summary>Profile heights of the main and the side carriageway.</summary>
        public double MainRoadHeight { get; private set; }

        public double SideRoadHeight { get; private set; }

        private Func<double, double, double, double, double> blend;
        private Func<double, double, double> level;

        /// <summary>
        /// The raised layer that runs across the mouth at its own level with its kerb lowered before it (a Gehwegüberfahrt, ADR 106
        /// M1.9); null without one.
        /// </summary>
        public OmsiRoadPieceCrossing Crossing { get; internal set; }

        /// <summary>
        /// The height over <see cref="OmsiRoadPieceFrame.OriginHeight"/> of the mouth's surface at a piece-local point: inside a
        /// <see cref="Crossing"/> the main carriageway's level, on it the crossing as lowered there, beyond it the mouth's base level
        /// blending into the side road's carriageway (without a crossing everywhere the latter). Only for a built layout.
        /// </summary>
        public double SurfaceAt(double x, double y)
        {
            if (level == null)
                throw new InvalidOperationException("The layout was not built.");
            return level(x, y);
        }

        /// <summary>
        /// The height over <see cref="OmsiRoadPieceFrame.OriginHeight"/> of a piece-local point in the mouth or the arm, as the shapes get it:
        /// the main road's surface plus <paramref name="mainLayerHeight"/>, blending over the arm's ramp into the side road's surface plus
        /// <paramref name="sideLayerHeight"/>, reached exactly at the port. Only for a built layout.
        /// </summary>
        public double HeightAt(double x, double y, double mainLayerHeight, double sideLayerHeight)
        {
            if (blend == null)
                throw new InvalidOperationException("The layout was not built.");
            return blend(x, y, mainLayerHeight, sideLayerHeight);
        }

        /// <summary>
        /// Lays out a piece with one mouth. <paramref name="mainLayers"/> and <paramref name="sideLayers"/> are the classified profiles
        /// as the splines show them (mirrored as the definition says, with the user's kinds). <paramref name="mainSpline"/> is the spline
        /// the piece replaces from <see cref="OmsiRoadPieceDefinition.StartStation"/> to <see cref="OmsiRoadPieceDefinition.EndStation"/>;
        /// <paramref name="sideSpline"/>, when given, starts at the port and sets its height, gradient and cant; without it the side road
        /// continues the main road's surface. <paramref name="mainProfileHeight"/> gives a main layer's height at t (as the spline shows it)
        /// as its profile strips draw it, crossfall included; without it every layer is flat at its <see cref="OmsiCrossSectionLayer.Height"/>.
        /// </summary>
        public static OmsiRoadPieceLayout Build(OmsiRoadPieceDefinition definition, OmsiCrossSectionLayers mainLayers, OmsiCrossSectionLayers sideLayers,
            OmsiSplineRecord mainSpline, OmsiSplineRecord sideSpline = null, double mainHalfCantWidth = OmsiSplineRecord.DefaultHalfCantWidth,
            double sideHalfCantWidth = OmsiSplineRecord.DefaultHalfCantWidth, Func<OmsiCrossSectionLayer, double, double> mainProfileHeight = null)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            if (mainLayers == null)
                throw new ArgumentNullException(nameof(mainLayers));
            if (sideLayers == null)
                throw new ArgumentNullException(nameof(sideLayers));
            if (mainSpline == null)
                throw new ArgumentNullException(nameof(mainSpline));
            var layout = new OmsiRoadPieceLayout();
            try
            {
                new Builder(layout, definition, mainLayers, sideLayers, mainSpline, sideSpline, mainHalfCantWidth, sideHalfCantWidth, mainProfileHeight).Run();
            }
            catch (ArithmeticException exception)
            {
                // Validation keeps the input finite and bounded; anything that still overflows is reported, not thrown at the editor.
                layout.Errors.Add("The piece cannot be laid out: " + exception.Message);
            }
            return layout;
        }

        // ---- Polygon helpers ----

        /// <summary>Ear clipping of a ring in piece-local plan coordinates; index triples, counter-clockwise.</summary>
        public static List<int[]> Triangulate(IReadOnlyList<OmsiPiecePoint> ring)
        {
            var points = new List<double[]>(ring.Count);
            foreach (var point in ring)
                points.Add(new[] { point.X, point.Y });
            return OmsiJunctionLayout.Triangulate(points);
        }

        /// <summary>Signed plan area of a ring, positive when counter-clockwise.</summary>
        public static double SignedArea(IReadOnlyList<OmsiPiecePoint> ring)
        {
            var area = 0.0;
            for (var index = 0; index < ring.Count; index++)
            {
                var a = ring[index];
                var b = ring[(index + 1) % ring.Count];
                area += a.X * b.Y - b.X * a.Y;
            }
            return area * 0.5;
        }

        /// <summary>True when no two edges of the ring cross or touch except neighbours at their shared point.</summary>
        public static bool IsSimple(IReadOnlyList<OmsiPiecePoint> ring)
        {
            var count = ring.Count;
            if (count < 3)
                return false;
            for (var first = 0; first < count; first++)
            {
                var a = ring[first];
                var b = ring[(first + 1) % count];
                for (var second = first + 1; second < count; second++)
                {
                    if (second == first + 1 || (second + 1) % count == first)
                        continue;
                    var c = ring[second];
                    var d = ring[(second + 1) % count];
                    if (SegmentsMeet(a.X, a.Y, b.X, b.Y, c.X, c.Y, d.X, d.Y))
                        return false;
                }
            }
            return true;
        }

        private static bool SegmentsMeet(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
        {
            double Cross(double ux, double uy, double vx, double vy) => ux * vy - uy * vx;
            var d1 = Cross(bx - ax, by - ay, cx - ax, cy - ay);
            var d2 = Cross(bx - ax, by - ay, dx - ax, dy - ay);
            var d3 = Cross(dx - cx, dy - cy, ax - cx, ay - cy);
            var d4 = Cross(dx - cx, dy - cy, bx - cx, by - cy);
            const double tiny = 1e-12;
            return (d1 > tiny && d2 < -tiny || d1 < -tiny && d2 > tiny) && (d3 > tiny && d4 < -tiny || d3 < -tiny && d4 > tiny);
        }

        // ---- Builder ----

        /// <summary>
        /// Works in a canonical plan where the mouth lies to the right: X = σ·(right of the main axis at the mouth), Y forward, origin on the
        /// main axis at the mouth's station; u = σ·t. Corners, bands and arm are built there and mapped to the piece's frame at the end.
        /// </summary>
        private sealed class Builder
        {
            private readonly OmsiRoadPieceLayout layout;
            private readonly OmsiRoadPieceDefinition definition;
            private readonly OmsiCrossSectionLayers mainLayers, sideLayers;
            private readonly OmsiSplineRecord mainSpline;
            private OmsiSplineRecord sideSpline;
            private readonly double mainHalfCant, sideHalfCant;

            private OmsiRoadPieceMouth mouth;
            private OmsiRoadPieceFrame frame;
            private double sigma, radius, edge, mouthStation, length, theta;
            private double ax, ay, nx, ny;
            private double mainRoadHeight, sideRoadHeight;

            /// <summary>The level the mouth starts at: the carriageway's, or the top of a raised layer running across the mouth beside it.</summary>
            private double baseHeight;

            /// <summary>The raised layer running across the mouth at its own level (a Gehwegüberfahrt), its kerb, and its band in canonical u.</summary>
            private OmsiCrossSectionLayer crossingLayer;
            private int crossingKerb = -1;
            private double crossingInner, crossingOuter;

            /// <summary>Whether the crossing's kerb runs across only because of the crossing (not with a layer beside the carriageway, A3).</summary>
            private bool crossingKerbOwn;

            /// <summary>Layers whose "does not meet the side road" is already said by the crossing's one warning.</summary>
            private readonly HashSet<int> reportedMisses = new HashSet<int>();

            /// <summary>Where the ramp down beyond a crossing ends along the arm; the arm starts no nearer (0 without one).</summary>
            private double crossingReach;

            /// <summary>Kerbs at the carriageway's edge that run across the mouth with the layer beyond them.</summary>
            private readonly HashSet<int> kerbsAcross = new HashSet<int>();
            private double sideUpEdge, sideDownEdge;
            private double armStart, rampStart, armEnd;
            private readonly Corner[] corners = new Corner[2];
            private readonly List<Pending> pending = new List<Pending>();
            private readonly Func<OmsiCrossSectionLayer, double, double> profileHeight;

            public Builder(OmsiRoadPieceLayout layout, OmsiRoadPieceDefinition definition, OmsiCrossSectionLayers mainLayers, OmsiCrossSectionLayers sideLayers,
                OmsiSplineRecord mainSpline, OmsiSplineRecord sideSpline, double mainHalfCant, double sideHalfCant,
                Func<OmsiCrossSectionLayer, double, double> profileHeight)
            {
                this.profileHeight = profileHeight ?? ((layer, t) => layer.Height);
                this.layout = layout;
                this.definition = definition;
                this.mainLayers = mainLayers;
                this.sideLayers = sideLayers;
                this.mainSpline = mainSpline;
                this.sideSpline = sideSpline;
                this.mainHalfCant = mainHalfCant;
                this.sideHalfCant = sideHalfCant;
            }

            private List<string> Errors => layout.Errors;
            private List<string> Warnings => layout.Warnings;

            public void Run()
            {
                Errors.AddRange(definition.Validate());
                if (definition.Mouths.Count != 1)
                    Errors.Add("A road piece in this version has exactly one mouth, this one has " + definition.Mouths.Count.ToString(CultureInfo.InvariantCulture) + ".");
                if (Errors.Count > 0)
                    return;
                mouth = definition.Mouths[0];
                if (!Prepare())
                    return;
                if (!BuildCorners())
                    return;
                armStart = Math.Max(corners[0].ArmDistance, corners[1].ArmDistance);
                PlaceCrossing();
                // The mouth reaches past the ramp down beyond a crossing, so the arm, its paths and the side road start at the base level.
                armStart = Math.Max(armStart, crossingReach);
                var mouthSide = sigma > 0 ? mainLayers.RightSide : mainLayers.LeftSide;
                foreach (var layer in mainLayers.Layers)
                    if (!mouthSide.Contains(layer))
                        Whole(layer);
                foreach (var layer in mouthSide)
                    MouthSideLayer(layer);
                if (!PlaceArm())
                    return;
                Arm();
                Mouth();
                Finish();
            }

            // ---- Setup ----

            private bool Prepare()
            {
                sigma = mouth.Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                length = definition.Length;
                mouthStation = mouth.Station;
                if (double.IsNaN(mainSpline.LengthMeters) || double.IsInfinity(mainSpline.LengthMeters) ||
                    double.IsNaN(mainSpline.RadiusMeters) || double.IsInfinity(mainSpline.RadiusMeters))
                    Errors.Add("The main spline's length or radius is not a finite number.");
                else if (definition.EndStation > mainSpline.LengthMeters + 0.001 || definition.StartStation < -0.001)
                    Errors.Add("The piece runs from " + Metres(definition.StartStation) + " to " + Metres(definition.EndStation) + " along a spline of " +
                               Metres(mainSpline.LengthMeters) + ".");
                var mainRoad = Carriageway(mainLayers);
                var sideRoad = Carriageway(sideLayers);
                if (mainRoad == null)
                    Errors.Add("The main road's profile has no carriageway.");
                if (sideRoad == null)
                    Errors.Add("The side road's profile has no carriageway.");
                if (Errors.Count > 0)
                    return false;
                double mainLeft = double.MaxValue, mainRight = double.MinValue;
                foreach (var layer in mainLayers.Layers)
                    if (layer.Side == OmsiLayerSide.Centre)
                    {
                        mainLeft = Math.Min(mainLeft, layer.Left);
                        mainRight = Math.Max(mainRight, layer.Right);
                    }
                edge = sigma > 0 ? mainRight : -mainLeft;
                double sideLeft = double.MaxValue, sideRight = double.MinValue;
                foreach (var layer in sideLayers.Layers)
                    if (layer.Side == OmsiLayerSide.Centre)
                    {
                        sideLeft = Math.Min(sideLeft, layer.Left);
                        sideRight = Math.Max(sideRight, layer.Right);
                    }
                // In the canonical plan the side road's right (t > 0) lies along n when the mouth is on the right.
                sideUpEdge = sigma > 0 ? sideRight : -sideLeft;
                sideDownEdge = sigma > 0 ? sideLeft : -sideRight;
                mainRoadHeight = mainRoad.Height;
                Base();
                FindCrossing();
                sideRoadHeight = sideRoad.Height;
                layout.MainRoadHeight = mainRoadHeight;
                layout.SideRoadHeight = sideRoadHeight;
                layout.BaseHeight = baseHeight;
                layout.blend = (x, y, main, side) => Blended(sigma * x + edge, y, main, side);
                layout.level = (x, y) => Level(sigma * x + edge, y);
                if (Math.Abs(definition.Radius) > 0.001 && Math.Abs(definition.Radius - mainSpline.RadiusMeters) > 0.01)
                    Warnings.Add("The piece was defined on a radius of " + Metres(definition.Radius) + ", the spline has " + Metres(mainSpline.RadiusMeters) +
                                 "; the spline's radius is used.");
                radius = Math.Abs(mainSpline.RadiusMeters) <= 0.001 ? 0.0 : sigma * mainSpline.RadiusMeters;
                theta = mouth.AngleDegrees * Math.PI / 180.0;
                ax = Math.Sin(theta);
                ay = Math.Cos(theta);
                nx = Math.Cos(theta);
                ny = -Math.Sin(theta);
                frame = new OmsiRoadPieceFrame(mainSpline, definition.StartStation, length, mouthStation, sigma * edge, mainHalfCant);
                layout.Frame = frame;
                if (radius != 0.0 && Math.Abs(radius) < edge + 50.0)
                    Warnings.Add("The main road's radius of " + Metres(Math.Abs(radius)) + " is tight for a mouth; check the corners.");
                return true;
            }

            /// <summary>
            /// Moves the mouth's base line out past the layers that lie against the carriageway and run across the mouth without setback, such as
            /// a sidewalk crossing a shared surface (A3): the corners start behind them, the mouth's surface starts at their level.
            /// A kerb between carriageway and such a layer runs across with it, lowered.
            /// </summary>
            private void Base()
            {
                baseHeight = mainRoadHeight;
                var kerbs = new List<int>();
                foreach (var layer in sigma > 0 ? mainLayers.RightSide : mainLayers.LeftSide)
                {
                    BandRange(layer, out var inner, out var outer);
                    if (inner > edge + 1e-6)
                        break;
                    Behaviours(layer, out var up, out var down, out var upSetback, out var downSetback);
                    if (layer.Kind == OmsiLayerKind.Kerb && outer - inner < 1e-6)
                    {
                        kerbs.Add(layer.Index);
                        continue;
                    }
                    if (up != OmsiLayerBehaviour.ContinuesAcross || down != OmsiLayerBehaviour.ContinuesAcross || upSetback > 1e-6 || downSetback > 1e-6)
                        break;
                    edge = outer;
                    if (layer.Kind != OmsiLayerKind.CyclePath)
                        baseHeight = Math.Max(baseHeight, layer.Height);
                    foreach (var kerb in kerbs)
                        kerbsAcross.Add(kerb);
                    kerbs.Clear();
                }
            }

            /// <summary>
            /// Finds the crossing (ADR 106, M1.9): the first raised layer on the mouth's side that runs across the mouth on both corners
            /// without setback, with a kerb at its inner edge and nothing raised between it and the carriageway, such as a sidewalk behind
            /// a parking verge. Its kerb runs across lowered and the mouth beyond it starts at its level.
            /// </summary>
            private void FindCrossing()
            {
                var kerbs = new List<int>();
                foreach (var layer in sigma > 0 ? mainLayers.RightSide : mainLayers.LeftSide)
                {
                    BandRange(layer, out var inner, out var outer);
                    if (layer.Kind == OmsiLayerKind.Kerb && outer - inner < 1e-6)
                    {
                        kerbs.Add(layer.Index);
                        continue;
                    }
                    var raised = layer.Height > mainRoadHeight + OmsiCrossSectionLayers.KerbRise + 1e-9;
                    Behaviours(layer, out var up, out var down, out var upSetback, out var downSetback);
                    var across = up == OmsiLayerBehaviour.ContinuesAcross && down == OmsiLayerBehaviour.ContinuesAcross && upSetback <= 1e-6 && downSetback <= 1e-6;
                    if (raised && across && layer.Kind != OmsiLayerKind.CyclePath && outer - inner > 1e-6)
                    {
                        foreach (var kerb in kerbs)
                        {
                            var kerbLayer = mainLayers.ByIndex(kerb);
                            if (kerbLayer == null)
                                continue;
                            BandRange(kerbLayer, out var kerbInner, out _);
                            if (Math.Abs(kerbInner - inner) < 1e-6)
                                crossingKerb = kerb;
                        }
                        if (crossingKerb < 0)
                            return;
                        crossingLayer = layer;
                        crossingInner = inner;
                        crossingOuter = outer;
                        crossingKerbOwn = kerbsAcross.Add(crossingKerb);
                        return;
                    }
                    if (raised)
                        return;
                    kerbs.Clear();
                }
            }

            /// <summary>
            /// Where the crossing's kerb meets the corners' kerb lines: between them it is lowered, over a transition before and after
            /// it comes up to its full height again. Without a meeting on both corners, or with one outside the piece, there is no crossing:
            /// the layer and its kerb do what they would do without one, and one warning says so.
            /// </summary>
            private void PlaceCrossing()
            {
                if (crossingLayer == null)
                    return;
                double None(double along) => 0.0;
                var upPath = KerbPath(corners[0], ReachFar());
                var downPath = KerbPath(corners[1], ReachFar());
                if (!Meet(upPath, crossingInner, None, out var upIndex, out var upShare) || !Meet(downPath, crossingInner, None, out var downIndex, out var downShare))
                {
                    // The layer and its kerb then find no meeting either; their own warnings would say the same again.
                    Warnings.Add(LayerName(crossingLayer) + " does not meet the side road at both corners, so it does not cross the mouth and its kerb is " +
                                 "not lowered there; both keep their full height.");
                    reportedMisses.Add(crossingLayer.Index);
                    reportedMisses.Add(crossingKerb);
                    DropCrossing();
                    return;
                }
                var from = PathAlong(upPath, upIndex, upShare);
                var to = PathAlong(downPath, downIndex, downShare);
                var loweredFrom = from + mouthStation;
                var loweredTo = to + mouthStation;
                if (loweredFrom < -1e-6 || loweredTo > length + 1e-6)
                {
                    // The layer then meets the side road outside the piece as well (its inner edge is the kerb's line) and is left out
                    // across the mouth; its kerb, on the same line, meets that corner outside the piece too and is left out on that side
                    // when it ends there. This one warning says all of that.
                    Warnings.Add(LayerName(crossingLayer) + " meets the side road's " + SideName(loweredFrom < -1e-6) + " corner outside the piece: it is " +
                                 "left out across the mouth, and its kerb is not lowered there and is left out where it meets that corner outside the " +
                                 "piece too; make the piece longer on that side.");
                    reportedMisses.Add(crossingLayer.Index);
                    if (crossingKerb >= 0)
                        reportedMisses.Add(crossingKerb);
                    DropCrossing();
                    return;
                }
                var transitionFrom = loweredFrom - OmsiRoadPieceCrossing.TransitionLength;
                var transitionTo = loweredTo + OmsiRoadPieceCrossing.TransitionLength;
                var kerbName = "The lowered kerb before " + LayerName(crossingLayer).Replace("Layer", "layer");
                if (transitionFrom < 0.0)
                    Warnings.Add(kerbName + " has only " + Metres(loweredFrom) + " before the mouth, up to the piece's start, for its transition of " +
                                 Metres(OmsiRoadPieceCrossing.TransitionLength) + "; it rises that much steeper.");
                if (transitionTo > length)
                    Warnings.Add(kerbName + " has only " + Metres(length - loweredTo) + " after the mouth, up to the piece's end, for its transition of " +
                                 Metres(OmsiRoadPieceCrossing.TransitionLength) + "; it rises that much steeper.");
                var width = crossingOuter - crossingInner;
                // The mouth beyond starts at the layer's outer edge as its strips draw it there, crossfall included, so no step opens.
                var layer = crossingLayer;
                var outerT = sigma * crossingOuter;
                var above = Math.Max(0.0, profileHeight(layer, outerT) - baseHeight);
                var crossing = new OmsiRoadPieceCrossing
                {
                    OuterRise = above, OuterRampWidth = above / RampGradient,
                    RiseAt = t => profileHeight(layer, t) - baseHeight,
                    ProfileRiseAt = t => profileHeight(layer, t) - mainRoadHeight,
                    LayerIndex = crossingLayer.Index, KerbIndex = crossingKerb, Sigma = sigma, InnerT = sigma * crossingInner, OuterT = outerT,
                    Rise = crossingLayer.Height - mainRoadHeight, RampWidth = Math.Min(OmsiRoadPieceCrossing.MaximumRampWidth, OmsiRoadPieceCrossing.RampShare * width),
                    LoweredFrom = loweredFrom, LoweredTo = loweredTo, TransitionFrom = Math.Max(0.0, transitionFrom), TransitionTo = Math.Min(length, transitionTo)
                };
                layout.Crossing = crossing;
                if (crossing.OuterRampWidth > 1e-9)
                    crossingReach = ReachOf(crossingOuter + crossing.OuterRampWidth);
            }

            /// <summary>No crossing after all: its kerb runs across only if it did so without it (beside a layer across the mouth, A3).</summary>
            private void DropCrossing()
            {
                if (crossingKerbOwn)
                    kerbsAcross.Remove(crossingKerb);
                crossingLayer = null;
            }

            /// <summary>
            /// How far along the arm the line u = <paramref name="level"/> reaches within the arm's corridor (between the side road's
            /// edges): past it every point of the arm lies beyond that line.
            /// </summary>
            private double ReachOf(double level)
            {
                var far = 0.0;
                var limit = ReachFar();
                const int samples = 8;
                for (var index = 0; index <= samples; index++)
                {
                    var offset = sideDownEdge + (sideUpEdge - sideDownEdge) * index / samples;
                    double U(double distance)
                    {
                        ArmPoint(distance, offset, out var x, out var y);
                        Curve(x, y, out _, out var u);
                        return u;
                    }
                    if (U(0.0) >= level)
                        continue;
                    double low = 0.0, high = 1.0;
                    while (U(high) < level && high < limit)
                        high *= 2.0;
                    if (U(high) < level)
                        continue;
                    for (var step = 0; step < 50; step++)
                    {
                        var middle = (low + high) * 0.5;
                        if (U(middle) < level)
                            low = middle;
                        else
                            high = middle;
                    }
                    far = Math.Max(far, high);
                }
                return far;
            }

            private bool InCrossing(OmsiCrossSectionLayer layer)
            {
                return layout.Crossing != null && (layer.Index == layout.Crossing.LayerIndex || layer.Index == layout.Crossing.KerbIndex);
            }

            /// <summary>A layer's height as <see cref="MainHeight"/> gives it, less how far the crossing is lowered there.</summary>
            private Func<double[], double> CrossingHeight(double layerHeight)
            {
                return point =>
                {
                    Curve(point[0], point[1], out var along, out var u);
                    return frame.SurfaceHeight(along + mouthStation, sigma * u) + layerHeight + CrossingDrop(along, u);
                };
            }

            /// <summary>How far the crossing lies below its own height at canonical (along, u); 0 off it.</summary>
            private double CrossingDrop(double along, double u)
            {
                return layout.Crossing?.Drop(along + mouthStation, sigma * u) ?? 0.0;
            }

            /// <summary>
            /// The mouth's surface at a canonical plan point: inside the crossing the main carriageway's level, on it the crossing as lowered,
            /// beyond it the mouth's base level blending into the side road, ramping down from the crossing's level first.
            /// </summary>
            private double Level(double x, double y)
            {
                var level = Blended(x, y, baseHeight, sideRoadHeight);
                var crossing = layout.Crossing;
                if (crossing == null)
                    return level;
                Curve(x, y, out var along, out var u);
                if (u < crossingInner - 1e-9)
                    return Blended(x, y, mainRoadHeight, sideRoadHeight);
                return level + crossing.Above(along + mouthStation, sigma * u);
            }

            private void Behaviours(OmsiCrossSectionLayer layer, out OmsiLayerBehaviour up, out OmsiLayerBehaviour down, out double upSetback, out double downSetback)
            {
                var upSettings = mouth.UpstreamLayers.Overrides;
                var downSettings = mouth.DownstreamLayers.Overrides;
                up = upSettings.Behaviours.TryGetValue(layer.Index, out var chosenUp) ? chosenUp : layer.Behaviour;
                down = downSettings.Behaviours.TryGetValue(layer.Index, out var chosenDown) ? chosenDown : layer.Behaviour;
                upSetback = upSettings.Setbacks.TryGetValue(layer.Index, out var upValue) ? upValue : upSettings.Behaviours.ContainsKey(layer.Index) ? 0.0 : layer.Setback;
                downSetback = downSettings.Setbacks.TryGetValue(layer.Index, out var downValue) ? downValue : downSettings.Behaviours.ContainsKey(layer.Index) ? 0.0 : layer.Setback;
            }

            private static OmsiCrossSectionLayer Carriageway(OmsiCrossSectionLayers layers)
            {
                OmsiCrossSectionLayer road = null;
                foreach (var layer in layers.Layers)
                    if (layer.Kind == OmsiLayerKind.Carriageway && (road == null || layer.Width > road.Width))
                        road = layer;
                return road;
            }

            // ---- Canonical plan ----

            /// <summary>Canonical plan point of (s - mouth station, u).</summary>
            private void Canon(double along, double u, out double x, out double y)
            {
                if (radius == 0.0)
                {
                    x = u;
                    y = along;
                    return;
                }
                var angle = along / radius;
                x = radius - (radius - u) * Math.Cos(angle);
                y = (radius - u) * Math.Sin(angle);
            }

            private void Curve(double x, double y, out double along, out double u)
            {
                if (radius == 0.0)
                {
                    along = y;
                    u = x;
                    return;
                }
                var sign = Math.Sign(radius);
                double vx = x - radius, vy = y;
                var rho = sign * Math.Sqrt(vx * vx + vy * vy);
                along = radius * Math.Atan2(sign * vy, -sign * vx);
                u = radius - rho;
            }

            /// <summary>Math angle of the main road's direction of increasing s at a station.</summary>
            private double EdgeHeading(double along)
            {
                var angle = radius == 0.0 ? 0.0 : along / radius;
                return Math.Atan2(Math.Cos(angle), Math.Sin(angle));
            }

            private double ArmDistance(double x, double y) => (x - edge) * ax + y * ay;
            private double ArmOffset(double x, double y) => (x - edge) * nx + y * ny;

            private void ArmPoint(double distance, double offset, out double x, out double y)
            {
                x = edge + distance * ax + offset * nx;
                y = distance * ay + offset * ny;
            }

            // ---- Corners ----

            private sealed class Corner
            {
                public bool Up;
                public double Radius, Flare, FlareRadius, InteriorDegrees;
                public double Kink;                     // a taper's kink off the main edge, radians
                public OmsiRoadPieceCornerKind Kind;
                public double Start;                    // along of the corner's start on the main edge
                public List<double[]> Path;             // x, y, heading, along, u, path length; corner then arm edge
                public double ArmDistance;              // of the corner's end
                public bool SideHasKerb;
            }

            private bool BuildCorners()
            {
                var sideRoad = Carriageway(sideLayers);
                for (var which = 0; which < 2; which++)
                {
                    var up = which == 0;
                    var given = up ? mouth.Upstream : mouth.Downstream;
                    var name = up ? "upstream" : "downstream";
                    var corner = new Corner { Up = up, Radius = given.Radius, Flare = given.Flare, Kind = given.Kind };
                    var interior = up ? 180.0 - mouth.AngleDegrees : mouth.AngleDegrees;
                    corner.InteriorDegrees = interior;
                    var sideList = SideList(up);
                    corner.SideHasKerb = sideList.Exists(layer => layer.Kind == OmsiLayerKind.Kerb);
                    var mainHasKerb = (sigma > 0 ? mainLayers.RightSide : mainLayers.LeftSide).Exists(layer => layer.Kind == OmsiLayerKind.Kerb && !kerbsAcross.Contains(layer.Index));
                    if (interior < TaperBelowDegrees)
                    {
                        var flare = Math.Max(corner.Flare, AutoTaperFlare(sideRoad.Width));
                        corner.Kind = OmsiRoadPieceCornerKind.Taper;
                        Warnings.Add("The " + name + " corner is acute at " + Degrees(interior) + ": it starts as a taper with a flare of " + Metres(flare) +
                                     " instead of " + Metres(corner.Flare) + ".");
                        corner.Flare = flare;
                    }
                    else if (corner.Kind == OmsiRoadPieceCornerKind.Kerb && !corner.SideHasKerb)
                    {
                        corner.Kind = OmsiRoadPieceCornerKind.Flat;
                        if (mainHasKerb)
                            Warnings.Add("The side road has no kerb on its " + SideName(up) + " side: the " + name + " corner is flat and the main road's kerb ends there.");
                    }
                    if (corner.Kind == OmsiRoadPieceCornerKind.Taper && corner.Flare > 0.0)
                        corner.Kink = Math.Atan(TaperWideningWidths * sideRoad.Width / corner.Flare);
                    if (!SolveCorner(corner))
                    {
                        Errors.Add("The " + name + " corner with a radius of " + Metres(corner.Radius) + (corner.Flare > 0.0 ? " and a flare of " + Metres(corner.Flare) : string.Empty) +
                                   " finds no place between main and side road" + (radius > 0.0 ? ": the main road's curve turns towards the side road. Choose a wider angle." : "."));
                        return false;
                    }
                    var start = corner.Start + mouthStation;
                    if (start < -0.001)
                        Errors.Add("The upstream corner reaches " + Metres(-start) + " before the piece's start; make the piece longer before the mouth or the corner smaller.");
                    if (start > length + 0.001)
                        Errors.Add("The downstream corner reaches " + Metres(start - length) + " past the piece's end; make the piece longer after the mouth or the corner smaller.");
                    if (interior < TaperBelowDegrees)
                        Warnings.Add("The acute " + name + " corner reaches " + Metres(Math.Abs(corner.Start)) + " along the main road and " +
                                     Metres(corner.ArmDistance) + " along the side road.");
                    corners[which] = corner;
                }
                return Errors.Count == 0;
            }

            /// <summary>The side road's layers on the corner's side, outwards from its carriageway.</summary>
            private List<OmsiCrossSectionLayer> SideList(bool up)
            {
                return (up ? sigma > 0 : sigma < 0) ? sideLayers.RightSide : sideLayers.LeftSide;
            }

            private static string SideName(bool up) => up ? "upstream" : "downstream";

            /// <summary>
            /// The end of a corner leaving the main edge at <paramref name="along"/>: a first arc of <paramref name="flareRadius"/> over half
            /// the turn when <paramref name="flareRadius"/> exceeds the corner's radius, then the corner's radius up to the side road's heading.
            /// A taper instead kinks off the main edge, widens straight over its flare (measured along the main road) and turns into the side
            /// road with the corner's radius (straight into it at radius 0).
            /// </summary>
            private void CornerEnd(Corner corner, double along, double flareRadius, List<double[]> sample, out double endX, out double endY)
            {
                Canon(along, edge, out var x, out var y);
                var heading = EdgeHeading(along);
                var armHeading = Math.Atan2(ay, ax);
                double turn, sign;
                if (corner.Up)
                {
                    sign = -1.0;
                    turn = Normalise(heading - armHeading);
                }
                else
                {
                    heading += Math.PI;
                    sign = 1.0;
                    turn = Normalise(armHeading - heading);
                }
                sample?.Add(new[] { x, y, heading });
                if (corner.Kind == OmsiRoadPieceCornerKind.Taper)
                {
                    var kink = Math.Min(corner.Kink, turn);
                    heading += sign * kink;
                    sample?.Add(new[] { x, y, heading });
                    if (corner.Flare > 0.0)
                    {
                        var straight = corner.Flare / Math.Cos(kink);
                        var steps = sample == null ? 1 : Math.Max(1, OmsiRoadPieceLayout.StepCount(straight / CornerStep));
                        double fromX = x, fromY = y;
                        for (var step = 1; step <= steps; step++)
                        {
                            x = fromX + Math.Cos(heading) * straight * step / steps;
                            y = fromY + Math.Sin(heading) * straight * step / steps;
                            sample?.Add(new[] { x, y, heading });
                        }
                    }
                    March(ref x, ref y, ref heading, sign, corner.Radius, turn - kink, sample);
                    endX = x;
                    endY = y;
                    return;
                }
                var first = flareRadius > corner.Radius + 1e-9 ? turn * 0.5 : 0.0;
                March(ref x, ref y, ref heading, sign, flareRadius, first, sample);
                March(ref x, ref y, ref heading, sign, corner.Radius, turn - first, sample);
                endX = x;
                endY = y;
            }

            private static void March(ref double x, ref double y, ref double heading, double sign, double arcRadius, double turn, List<double[]> sample)
            {
                if (turn <= 0.0)
                    return;
                if (arcRadius <= 1e-9)
                {
                    heading += sign * turn;
                    if (sample != null)
                        sample.Add(new[] { x, y, heading });
                    return;
                }
                var cx = x + sign * arcRadius * -Math.Sin(heading);
                var cy = y + sign * arcRadius * Math.Cos(heading);
                var start = heading;
                var steps = sample == null ? 1 : Math.Max(1, OmsiRoadPieceLayout.StepCount(Math.Max(turn / (2.0 * Math.PI / 180.0), turn * arcRadius / CornerStep)));
                for (var step = 1; step <= steps; step++)
                {
                    var angle = start + sign * turn * step / steps;
                    var px = cx - sign * arcRadius * -Math.Sin(angle);
                    var py = cy - sign * arcRadius * Math.Cos(angle);
                    sample?.Add(new[] { px, py, angle });
                    if (step == steps)
                    {
                        x = px;
                        y = py;
                        heading = angle;
                    }
                }
            }

            private static double Normalise(double angle)
            {
                var full = 2.0 * Math.PI;
                angle %= full;
                if (angle < 0.0)
                    angle += full;
                return angle;
            }

            /// <summary>Signed distance of a point from the side carriageway's edge on the corner's side, positive outside the side road.</summary>
            private double FromSideEdge(Corner corner, double x, double y)
            {
                var offset = ArmOffset(x, y);
                return corner.Up ? offset - sideUpEdge : sideDownEdge - offset;
            }

            private bool SolveCorner(Corner corner)
            {
                var direction = corner.Up ? -1.0 : 1.0;
                // Where the main edge crosses the side carriageway's edge.
                if (!Root(along => { Canon(along, edge, out var x, out var y); return FromSideEdge(corner, x, y); }, 0.0, direction, out var crossing))
                    return false;
                if (!StartFor(corner, corner.Radius, crossing, direction, out var plain))
                    return false;
                corner.Start = plain;
                corner.FlareRadius = corner.Radius;
                if (corner.Flare > 0.0 && corner.Kind != OmsiRoadPieceCornerKind.Taper)
                {
                    double low = Math.Max(corner.Radius, 0.01), high = low;
                    var reached = false;
                    while (high < 4000.0)
                    {
                        high *= 2.0;
                        if (!StartFor(corner, high, crossing, direction, out var trial))
                            break;
                        if (Math.Abs(trial - plain) >= corner.Flare)
                        {
                            reached = true;
                            break;
                        }
                        low = high;
                    }
                    if (!reached)
                    {
                        Warnings.Add("The " + SideName(corner.Up) + " corner's flare of " + Metres(corner.Flare) + " cannot be reached; it is built as long as it can be.");
                        high = low;
                    }
                    else
                        for (var iteration = 0; iteration < 60; iteration++)
                        {
                            var middle = 0.5 * (low + high);
                            if (!StartFor(corner, middle, crossing, direction, out var start))
                                return false;
                            if (Math.Abs(start - plain) < corner.Flare)
                                low = middle;
                            else
                                high = middle;
                        }
                    StartFor(corner, high, crossing, direction, out var found);
                    corner.Start = found;
                    corner.FlareRadius = high;
                    corner.Flare = Math.Abs(corner.Start - plain);
                }
                var sample = new List<double[]>();
                CornerEnd(corner, corner.Start, corner.FlareRadius, sample, out var endX, out var endY);
                var path = new List<double[]>();
                foreach (var point in sample)
                {
                    if (path.Count > 0)
                    {
                        var last = path[path.Count - 1];
                        if (Math.Abs(last[0] - point[0]) < 1e-9 && Math.Abs(last[1] - point[1]) < 1e-9)
                        {
                            last[2] = point[2];
                            continue;
                        }
                    }
                    path.Add(new[] { point[0], point[1], point[2] });
                }
                // Snap the end onto the side carriageway's edge (the root leaves well under a micrometre).
                var endDistance = ArmDistance(endX, endY);
                ArmPoint(endDistance, corner.Up ? sideUpEdge : sideDownEdge, out var snapX, out var snapY);
                path[path.Count - 1][0] = snapX;
                path[path.Count - 1][1] = snapY;
                path[path.Count - 1][2] = Math.Atan2(ay, ax);
                corner.ArmDistance = endDistance;
                corner.Path = path;
                return true;
            }

            /// <summary>The start along the main edge for which a corner with this flare radius ends on the side carriageway's edge.</summary>
            private bool StartFor(Corner corner, double flareRadius, double crossing, double direction, out double start)
            {
                double Miss(double along)
                {
                    CornerEnd(corner, along, flareRadius, null, out var x, out var y);
                    return FromSideEdge(corner, x, y);
                }

                return Root(Miss, crossing, direction, out start);
            }

            /// <summary>The first sign change of <paramref name="function"/> scanning from <paramref name="from"/> in <paramref name="direction"/>, refined.</summary>
            private static bool Root(Func<double, double> function, double from, double direction, out double root)
            {
                root = from;
                var previous = function(from);
                if (Math.Abs(previous) < 1e-12)
                    return true;
                const double scanStep = 0.25;
                for (var step = 1; step <= 4000; step++)
                {
                    var at = from + direction * scanStep * step;
                    var value = function(at);
                    if (Math.Sign(value) != Math.Sign(previous))
                    {
                        double low = at - direction * scanStep, high = at, lowValue = previous;
                        for (var iteration = 0; iteration < 100; iteration++)
                        {
                            var middle = 0.5 * (low + high);
                            var middleValue = function(middle);
                            if (Math.Sign(middleValue) == Math.Sign(lowValue))
                            {
                                low = middle;
                                lowValue = middleValue;
                            }
                            else
                                high = middle;
                        }
                        root = 0.5 * (low + high);
                        return true;
                    }
                    previous = value;
                }
                return false;
            }

            // ---- Main road layers ----

            private void BandRange(OmsiCrossSectionLayer layer, out double inner, out double outer)
            {
                inner = Math.Min(sigma * layer.Left, sigma * layer.Right);
                outer = Math.Max(sigma * layer.Left, sigma * layer.Right);
            }

            private List<double> Stations(double from, double to)
            {
                var list = new List<double>();
                var count = Math.Max(1, OmsiRoadPieceLayout.StepCount(Math.Abs(to - from) / Step - 1e-9));
                for (var index = 0; index <= count; index++)
                    list.Add(from + (to - from) * index / count);
                return list;
            }

            private void Whole(OmsiCrossSectionLayer layer)
            {
                BandRange(layer, out var inner, out var outer);
                var shape = new OmsiRoadPieceShape { Role = OmsiRoadPieceShapeRole.MainLayer, Part = OmsiRoadPieceShapePart.Whole, Kind = layer.Kind, LayerIndex = layer.Index };
                var points = new List<double[]>();
                var line = outer - inner < 1e-6;
                var alongs = Stations(-mouthStation, length - mouthStation);
                foreach (var along in alongs)
                    points.Add(CurvePoint(along, inner));
                if (!line)
                    for (var index = alongs.Count - 1; index >= 0; index--)
                        points.Add(CurvePoint(alongs[index], outer));
                Add(shape, points, line, MainHeight(layer.Height));
            }

            private double[] CurvePoint(double along, double u)
            {
                Canon(along, u, out var x, out var y);
                return new[] { x, y };
            }

            private void MouthSideLayer(OmsiCrossSectionLayer layer)
            {
                if (kerbsAcross.Contains(layer.Index))
                {
                    Across(layer, 0.0);
                    return;
                }
                Behaviours(layer, out var upBehaviour, out var downBehaviour, out var upSetback, out var downSetback);
                var across = upBehaviour == OmsiLayerBehaviour.ContinuesAcross || downBehaviour == OmsiLayerBehaviour.ContinuesAcross;
                if (across && upBehaviour != downBehaviour)
                {
                    Warnings.Add(LayerName(layer) + " continues across the mouth at one corner only; it ends at both corners.");
                    upBehaviour = upBehaviour == OmsiLayerBehaviour.ContinuesAcross ? OmsiLayerBehaviour.EndsAtCorner : upBehaviour;
                    downBehaviour = downBehaviour == OmsiLayerBehaviour.ContinuesAcross ? OmsiLayerBehaviour.EndsAtCorner : downBehaviour;
                    across = false;
                }
                if (across)
                {
                    Across(layer, Math.Max(upSetback, downSetback));
                    return;
                }
                CornerPart(layer, corners[0], upBehaviour);
                CornerPart(layer, corners[1], downBehaviour);
            }

            private static string LayerName(OmsiCrossSectionLayer layer)
            {
                return "Layer " + layer.Index.ToString(CultureInfo.InvariantCulture) + " (" + OmsiCrossSectionLayers.Word(layer.Kind) + ")";
            }

            private void CornerPart(OmsiCrossSectionLayer layer, Corner corner, OmsiLayerBehaviour behaviour)
            {
                var name = SideName(corner.Up);
                if (behaviour == OmsiLayerBehaviour.FollowsCorner)
                {
                    if (layer.Kind == OmsiLayerKind.Kerb && corner.Kind == OmsiRoadPieceCornerKind.Taper)
                        behaviour = OmsiLayerBehaviour.EndsAtCorner;
                    else
                    {
                        var match = Match(layer, corner);
                        if (match != null)
                        {
                            Follow(layer, corner, match);
                            return;
                        }
                        if (layer.Kind != OmsiLayerKind.Kerb)
                            Warnings.Add(LayerName(layer) + " cannot follow the " + name + " corner: the side road has no " + OmsiCrossSectionLayers.Word(layer.Kind) +
                                         " on its " + name + " side. It ends at the corner.");
                        behaviour = OmsiLayerBehaviour.EndsAtCorner;
                    }
                }
                Ends(layer, corner);
            }

            /// <summary>The side road's layer a main layer turns into round a corner: same kind, then the same place in the order outwards.</summary>
            private OmsiCrossSectionLayer Match(OmsiCrossSectionLayer layer, Corner corner)
            {
                var mainList = sigma > 0 ? mainLayers.RightSide : mainLayers.LeftSide;
                var rank = 0;
                foreach (var other in mainList)
                {
                    if (other == layer)
                        break;
                    if (other.Kind == layer.Kind)
                        rank++;
                }
                foreach (var candidate in SideList(corner.Up))
                    if (candidate.Kind == layer.Kind && rank-- == 0)
                        return candidate;
                return null;
            }

            /// <summary>The corner's kerb line as (along, u) with path points, from the main edge out along the side road's edge far beyond the arm.</summary>
            private List<double[]> KerbPath(Corner corner, double armTo)
            {
                var path = new List<double[]>();
                foreach (var point in corner.Path)
                    path.Add(point);
                var offset = corner.Up ? sideUpEdge : sideDownEdge;
                var heading = Math.Atan2(ay, ax);
                var count = Math.Max(1, OmsiRoadPieceLayout.StepCount((armTo - corner.ArmDistance) / Step));
                for (var index = 1; index <= count; index++)
                {
                    ArmPoint(corner.ArmDistance + (armTo - corner.ArmDistance) * index / count, offset, out var x, out var y);
                    path.Add(new[] { x, y, heading });
                }
                var withCurve = new List<double[]>(path.Count);
                foreach (var point in path)
                {
                    Curve(point[0], point[1], out var along, out var u);
                    withCurve.Add(new[] { point[0], point[1], point[2], along, u });
                }
                return withCurve;
            }

            /// <summary>Where an edge at u = <paramref name="level"/> + offset(along) first meets the kerb path: (path index, share).</summary>
            private static bool Meet(List<double[]> path, double level, Func<double, double> offset, out int index, out double share)
            {
                index = 0;
                share = 0.0;
                double Gap(double[] point) => point[4] - level - offset(point[3]);
                var previous = Gap(path[0]);
                if (previous >= -1e-9)
                    return true;
                for (var at = 1; at < path.Count; at++)
                {
                    var gap = Gap(path[at]);
                    if (gap >= 0.0)
                    {
                        index = at - 1;
                        share = previous / (previous - gap);
                        return true;
                    }
                    previous = gap;
                }
                return false;
            }

            private static double[] Between(List<double[]> path, int index, double share)
            {
                if (share <= 0.0 || index + 1 >= path.Count)
                    return new[] { path[index][0], path[index][1] };
                var a = path[index];
                var b = path[index + 1];
                return new[] { a[0] + (b[0] - a[0]) * share, a[1] + (b[1] - a[1]) * share };
            }

            /// <summary>Points of the band's edge from one along to another (both included).</summary>
            private void EdgeRun(List<double[]> points, double from, double to, double level, Func<double, double> offset)
            {
                foreach (var along in Stations(from, to))
                    points.Add(CurvePoint(along, level + offset(along)));
            }

            /// <summary>The kerb path's points strictly between two meetings, in the order from the first to the second.</summary>
            private static void PathRun(List<double[]> points, List<double[]> path, int fromIndex, double fromShare, int toIndex, double toShare)
            {
                var forward = toIndex > fromIndex || toIndex == fromIndex && toShare >= fromShare;
                if (forward)
                {
                    for (var at = fromIndex + 1; at <= toIndex; at++)
                        if (at > fromIndex && (at < toIndex || toShare > 0.0) && at < path.Count)
                            points.Add(new[] { path[at][0], path[at][1] });
                }
                else
                {
                    for (var at = fromIndex; at > toIndex; at--)
                        if (at > 0 && (at < fromIndex || fromShare > 0.0))
                            points.Add(new[] { path[at][0], path[at][1] });
                }
            }

            private double PathAlong(List<double[]> path, int index, double share)
            {
                var point = Between(path, index, share);
                Curve(point[0], point[1], out var along, out _);
                return along;
            }

            /// <summary>The layer ends where it meets the corner's kerb line: one part before (upstream) or after (downstream) the mouth.</summary>
            private void Ends(OmsiCrossSectionLayer layer, Corner corner)
            {
                BandRange(layer, out var inner, out var outer);
                var line = outer - inner < 1e-6;
                var path = KerbPath(corner, ReachFar());
                double None(double along) => 0.0;
                var shape = new OmsiRoadPieceShape
                {
                    Role = OmsiRoadPieceShapeRole.MainLayer, Part = corner.Up ? OmsiRoadPieceShapePart.BeforeMouth : OmsiRoadPieceShapePart.AfterMouth,
                    Kind = layer.Kind, LayerIndex = layer.Index, Behaviour = OmsiLayerBehaviour.EndsAtCorner, Upstream = corner.Up
                };
                var pieceEnd = corner.Up ? -mouthStation : length - mouthStation;
                if (!Meet(path, inner, None, out var innerIndex, out var innerShare) || !Meet(path, outer, None, out var outerIndex, out var outerShare))
                {
                    if (!reportedMisses.Contains(layer.Index))
                        Warnings.Add(LayerName(layer) + " does not meet the side road at the " + SideName(corner.Up) + " corner; it runs on unchanged.");
                    var whole = new List<double[]>();
                    EdgeRun(whole, pieceEnd, 0.0, inner, None);
                    if (!line)
                        EdgeRun(whole, 0.0, pieceEnd, outer, None);
                    Add(shape, whole, line, MainHeight(layer.Height));
                    return;
                }
                var innerAlong = PathAlong(path, innerIndex, innerShare);
                var outerAlong = PathAlong(path, outerIndex, outerShare);
                if (corner.Up ? Math.Min(innerAlong, outerAlong) < pieceEnd - 1e-6 : Math.Max(innerAlong, outerAlong) > pieceEnd + 1e-6)
                {
                    if (!reportedMisses.Contains(layer.Index))
                        Warnings.Add(LayerName(layer) + " meets the side road outside the piece at the " + SideName(corner.Up) + " corner; it is left out there.");
                    return;
                }
                var points = new List<double[]>();
                EdgeRun(points, pieceEnd, innerAlong, inner, None);
                if (!line)
                {
                    PathRun(points, path, innerIndex, innerShare, outerIndex, outerShare);
                    EdgeRun(points, outerAlong, pieceEnd, outer, None);
                }
                Add(shape, points, line, MainHeight(layer.Height));
            }

            private double ReachFar()
            {
                return Math.Max(corners[0].ArmDistance, corners[1].ArmDistance) + 200.0;
            }

            /// <summary>The layer runs on across the mouth, shifted outwards by <paramref name="setback"/> in an S over a few metres.</summary>
            private void Across(OmsiCrossSectionLayer layer, double setback)
            {
                BandRange(layer, out var inner, out var outer);
                var line = outer - inner < 1e-6;
                var upPath = KerbPath(corners[0], ReachFar());
                var downPath = KerbPath(corners[1], ReachFar());
                double None(double along) => 0.0;
                Func<double, double> offset = None;
                if (setback > 1e-6)
                    foreach (var other in sigma > 0 ? mainLayers.RightSide : mainLayers.LeftSide)
                    {
                        BandRange(other, out var otherInner, out var otherOuter);
                        if (other == layer || otherInner < outer - 1e-6 || otherInner >= outer + setback - 1e-6)
                            continue;
                        Behaviours(other, out var otherUp, out var otherDown, out var otherUpSetback, out var otherDownSetback);
                        var moves = otherUp == OmsiLayerBehaviour.ContinuesAcross && otherDown == OmsiLayerBehaviour.ContinuesAcross &&
                                    Math.Min(otherUpSetback, otherDownSetback) >= setback - 1e-6;
                        if (!moves)
                            Warnings.Add(LayerName(layer) + " set back by " + Metres(setback) + " overlaps " + LayerName(other).Replace("Layer", "layer") + " beside the mouth.");
                    }
                if (setback > 1e-6)
                {
                    var shift = Math.Max(4.0 * setback, 5.0);
                    if (!Meet(upPath, inner + setback, None, out var ui, out var us) || !Meet(downPath, inner + setback, None, out var di, out var ds))
                    {
                        Warnings.Add(LayerName(layer) + " with a setback of " + Metres(setback) + " does not meet the side road; it runs on without setback.");
                    }
                    else
                    {
                        var from = PathAlong(upPath, ui, us);
                        var to = PathAlong(downPath, di, ds);
                        if (from - shift < -mouthStation || to + shift > length - mouthStation)
                            Warnings.Add(LayerName(layer) + ": its setback of " + Metres(setback) + " needs " + Metres(shift) +
                                         " on either side of the mouth and is cut short at the piece's edge.");
                        offset = along =>
                        {
                            double share;
                            if (along < from)
                                share = Smooth((along - (from - shift)) / shift);
                            else if (along > to)
                                share = Smooth(((to + shift) - along) / shift);
                            else
                                share = 1.0;
                            if (along <= -mouthStation + 1e-9 || along >= length - mouthStation - 1e-9)
                                share = Math.Min(share, 0.0);
                            return setback * share;
                        };
                        Gap(layer, inner, upPath, true, from - shift, offset);
                        Gap(layer, inner, downPath, false, to + shift, offset);
                    }
                }
                var start = -mouthStation;
                var end = length - mouthStation;
                if (!Meet(upPath, inner, offset, out var upInner, out var upInnerShare) || !Meet(upPath, outer, offset, out var upOuter, out var upOuterShare) ||
                    !Meet(downPath, inner, offset, out var downInner, out var downInnerShare) || !Meet(downPath, outer, offset, out var downOuter, out var downOuterShare))
                {
                    if (!reportedMisses.Contains(layer.Index))
                        Warnings.Add(LayerName(layer) + " does not meet the side road; it runs on unchanged.");
                    var whole = new List<double[]>();
                    EdgeRun(whole, start, end, inner, offset);
                    if (!line)
                        EdgeRun(whole, end, start, outer, offset);
                    Add(new OmsiRoadPieceShape { Role = OmsiRoadPieceShapeRole.MainLayer, Part = OmsiRoadPieceShapePart.Whole, Kind = layer.Kind, LayerIndex = layer.Index },
                        whole, line, MainHeight(layer.Height));
                    return;
                }
                var upInnerAlong = PathAlong(upPath, upInner, upInnerShare);
                var upOuterAlong = PathAlong(upPath, upOuter, upOuterShare);
                var downInnerAlong = PathAlong(downPath, downInner, downInnerShare);
                var downOuterAlong = PathAlong(downPath, downOuter, downOuterShare);
                if (Math.Min(upInnerAlong, upOuterAlong) < start - 1e-6 || Math.Max(downInnerAlong, downOuterAlong) > end + 1e-6)
                {
                    if (!reportedMisses.Contains(layer.Index))
                        Warnings.Add(LayerName(layer) + " crosses the side road outside the piece; it is left out across the mouth.");
                    return;
                }

                OmsiRoadPieceShape Part(OmsiRoadPieceShapePart part, bool? up) => new OmsiRoadPieceShape
                {
                    Role = OmsiRoadPieceShapeRole.MainLayer, Part = part, Kind = layer.Kind, LayerIndex = layer.Index, Behaviour = OmsiLayerBehaviour.ContinuesAcross, Upstream = up,
                    Shift = station => sigma * offset(station - mouthStation)
                };

                var before = new List<double[]>();
                EdgeRun(before, start, upInnerAlong, inner, offset);
                if (!line)
                {
                    PathRun(before, upPath, upInner, upInnerShare, upOuter, upOuterShare);
                    EdgeRun(before, upOuterAlong, start, outer, offset);
                }
                var crossing = InCrossing(layer);
                var bandHeight = crossing ? CrossingHeight(layer.Height) : MainHeight(layer.Height);
                Add(Part(OmsiRoadPieceShapePart.BeforeMouth, true), before, line, bandHeight);

                var over = new List<double[]>();
                EdgeRun(over, upInnerAlong, downInnerAlong, inner, offset);
                if (!line)
                {
                    PathRun(over, downPath, downInner, downInnerShare, downOuter, downOuterShare);
                    EdgeRun(over, downOuterAlong, upOuterAlong, outer, offset);
                    PathRun(over, upPath, upOuter, upOuterShare, upInner, upInnerShare);
                }
                var raised = layer.Kind != OmsiLayerKind.CyclePath;
                var overShape = Part(OmsiRoadPieceShapePart.AcrossMouth, null);
                overShape.Raised = raised;
                overShape.Lowered = kerbsAcross.Contains(layer.Index);
                if (raised)
                    Add(overShape, over, line, bandHeight);
                else
                    Add(overShape, over, line, point => Blended(point[0], point[1], mainRoadHeight, sideRoadHeight));

                var after = new List<double[]>();
                EdgeRun(after, downInnerAlong, end, inner, offset);
                if (!line)
                {
                    EdgeRun(after, end, downOuterAlong, outer, offset);
                    PathRun(after, downPath, downOuter, downOuterShare, downInner, downInnerShare);
                }
                Add(Part(OmsiRoadPieceShapePart.AfterMouth, false), after, line, bandHeight);
            }

            /// <summary>
            /// The room between a layer's own inner edge and its inner edge set back, from where the setback begins up to the corner: filled
            /// with the layer next to it inwards, so no hole opens beside the mouth.
            /// </summary>
            private void Gap(OmsiCrossSectionLayer layer, double inner, List<double[]> path, bool up, double far, Func<double, double> offset)
            {
                double None(double along) => 0.0;
                if (!Meet(path, inner, None, out var plainIndex, out var plainShare) || !Meet(path, inner, offset, out var setIndex, out var setShare))
                    return;
                var plainAlong = PathAlong(path, plainIndex, plainShare);
                var setAlong = PathAlong(path, setIndex, setShare);
                var start = up ? Math.Max(far, -mouthStation) : Math.Min(far, length - mouthStation);
                if (up ? start >= plainAlong - 1e-6 : start <= plainAlong + 1e-6)
                    return;
                OmsiCrossSectionLayer neighbour = null;
                foreach (var other in mainLayers.Layers)
                {
                    BandRange(other, out var otherInner, out var otherOuter);
                    if (other != layer && Math.Abs(otherOuter - inner) < 1e-6 && otherOuter - otherInner > 1e-6)
                        neighbour = other;
                }
                if (neighbour == null)
                    neighbour = Carriageway(mainLayers);
                var points = new List<double[]>();
                EdgeRun(points, start, plainAlong, inner, None);
                PathRun(points, path, plainIndex, plainShare, setIndex, setShare);
                EdgeRun(points, setAlong, start, inner, offset);
                Add(new OmsiRoadPieceShape
                {
                    Role = OmsiRoadPieceShapeRole.MainLayer, Part = OmsiRoadPieceShapePart.SetbackGap, Kind = neighbour.Kind, LayerIndex = neighbour.Index,
                    Behaviour = OmsiLayerBehaviour.ContinuesAcross, Upstream = up
                }, points, false, MainHeight(neighbour.Height));
            }

            private static double Smooth(double share)
            {
                share = Math.Max(0.0, Math.Min(1.0, share));
                return share * share * (3.0 - 2.0 * share);
            }

            /// <summary>
            /// The layer runs along the main road up to the corner, then parallel to the kerb line round it and along the arm's edge, its
            /// distance from the kerb blending from the main layer's to the side layer's, and ends at the arm's start exactly in the side layer.
            /// </summary>
            private void Follow(OmsiCrossSectionLayer layer, Corner corner, OmsiCrossSectionLayer match)
            {
                BandRange(layer, out var inner, out var outer);
                var line = outer - inner < 1e-6 && match.Width < 1e-6;
                var sideEdge = corner.Up ? sideUpEdge : sideDownEdge;
                double SideOffset(double value) => corner.Up ? value - sideEdge : sideEdge - value;
                double sideA = SideOffset(sigma * match.Left), sideB = SideOffset(sigma * match.Right);
                var sideInner = Math.Min(sideA, sideB);
                var sideOuter = Math.Max(sideA, sideB);
                var mainInner = inner - edge;
                var mainOuter = outer - edge;
                var pieceEnd = corner.Up ? -mouthStation : length - mouthStation;
                var path = KerbPath(corner, Math.Max(armStart, corner.ArmDistance));
                var lengths = new double[path.Count];
                for (var index = 1; index < path.Count; index++)
                    lengths[index] = lengths[index - 1] + Math.Sqrt(Square(path[index][0] - path[index - 1][0]) + Square(path[index][1] - path[index - 1][1]));
                var total = Math.Max(lengths[path.Count - 1], 1e-9);
                // At a taper the band's edges leave the main road where their parallels meet them (a mitre), the outer one furthest out.
                var innerLine = Offset(path, lengths, total, corner.Up, mainInner, sideInner, out var innerStart);
                var outerLine = Offset(path, lengths, total, corner.Up, mainOuter, sideOuter, out var outerStart);
                var shares = new List<double>();
                var points = new List<double[]>();
                foreach (var along in Stations(pieceEnd, innerStart))
                {
                    points.Add(CurvePoint(along, inner));
                    shares.Add(0.0);
                }
                for (var index = 1; index < innerLine.Count; index++)
                {
                    points.Add(new[] { innerLine[index][0], innerLine[index][1] });
                    shares.Add(innerLine[index][2]);
                }
                if (!line)
                {
                    for (var index = outerLine.Count - 1; index >= 1; index--)
                    {
                        points.Add(new[] { outerLine[index][0], outerLine[index][1] });
                        shares.Add(outerLine[index][2]);
                    }
                    foreach (var along in Stations(outerStart, pieceEnd))
                    {
                        points.Add(CurvePoint(along, outer));
                        shares.Add(0.0);
                    }
                }
                var shape = new OmsiRoadPieceShape
                {
                    Role = OmsiRoadPieceShapeRole.MainLayer, Part = OmsiRoadPieceShapePart.RoundCorner, Kind = layer.Kind, LayerIndex = layer.Index,
                    Behaviour = OmsiLayerBehaviour.FollowsCorner, Upstream = corner.Up,
                    Lowered = layer.Kind == OmsiLayerKind.Kerb && corner.Kind == OmsiRoadPieceCornerKind.Flat
                };
                var mainHeight = layer.Height;
                var sideHeight = match.Height;
                var targetMain = baseHeight + sideHeight - sideRoadHeight;
                for (var index = 0; index < points.Count; index++)
                    points[index] = new[] { points[index][0], points[index][1], shares[index] };
                Add(shape, points, line, point => Blended(point[0], point[1], mainHeight + (targetMain - mainHeight) * Smooth(point[2]), sideHeight));
                shape.PartnerLayerIndex = match.Index;
                // The same construction as the part's own edges, for any position across both profiles: the generator lays out each strip
                // of the layer between two such lines, so a strip meets its partner strip of the side road exactly at the arm's start.
                shape.Parallel = (mainT, sideT, mainLayerHeight, sideLayerHeight) =>
                {
                    var parallel = Offset(path, lengths, total, corner.Up, sigma * mainT - edge, SideOffset(sigma * sideT), out var lineStart);
                    var target = baseHeight + sideLayerHeight - sideRoadHeight;
                    var result = new OmsiRoadPieceParallelLine { KerbLength = total };
                    // At a taper every line of the part begins where its outer edge leaves the main road: up to its own mitre it runs
                    // along the main road, so the bands start across the band the spline draws up to there, without a gap or overlap.
                    // Every such line, the outer edge too, counts its shares from the corner's start, so MainV gives each point the v of the
                    // main road at its station: the lead point and a line's own mitre lie before the start, with a negative share.
                    if (corner.Kind == OmsiRoadPieceCornerKind.Taper && Math.Abs(lineStart - corner.Start) < Math.Abs(outerStart - corner.Start) - 1e-6)
                    {
                        Canon(outerStart, sigma * mainT, out var leadX, out var leadY);
                        result.KerbStart = corner.Start + mouthStation;
                        result.Points.Add(new OmsiPiecePoint(outerStart + mouthStation, mainT, sigma * (leadX - edge), leadY, Blended(leadX, leadY, mainLayerHeight, sideLayerHeight)));
                        result.Shares.Add(KerbShare(corner, outerStart, total));
                    }
                    else if (corner.Kind == OmsiRoadPieceCornerKind.Taper && Math.Abs(lineStart - corner.Start) > 1e-9)
                        result.KerbStart = corner.Start + mouthStation;
                    foreach (var point in parallel)
                    {
                        Curve(point[0], point[1], out var along, out var u);
                        var height = Blended(point[0], point[1], mainLayerHeight + (target - mainLayerHeight) * Smooth(point[2]), sideLayerHeight);
                        result.Points.Add(new OmsiPiecePoint(along + mouthStation, sigma * u, sigma * (point[0] - edge), point[1], height));
                        result.Shares.Add(point[2]);
                    }
                    return result;
                };
            }

            /// <summary>
            /// A line parallel to the kerb path at a distance blending from <paramref name="mainDistance"/> to <paramref name="sideDistance"/>
            /// on the land side; loops where the distance exceeds the curve's radius are cut out. Points are x, y and the blend share.
            /// <paramref name="startAlong"/> is the station where the line leaves the main band's edge at <paramref name="mainDistance"/>: the
            /// corner's start, or at a taper's kink the line's first crossing of that edge, where it begins mitred (ADR 106, acute angles).
            /// </summary>
            private List<double[]> Offset(List<double[]> path, double[] lengths, double total, bool up, double mainDistance, double sideDistance, out double startAlong)
            {
                var corner = corners[up ? 0 : 1];
                startAlong = corner.Start;
                var result = new List<double[]>();
                for (var index = 0; index < path.Count; index++)
                {
                    var share = lengths[index] / total;
                    var distance = mainDistance + (sideDistance - mainDistance) * Smooth(share);
                    var heading = path[index][2];
                    double normalX, normalY;
                    if (up)
                    {
                        normalX = Math.Sin(heading);
                        normalY = -Math.Cos(heading);
                    }
                    else
                    {
                        normalX = -Math.Sin(heading);
                        normalY = Math.Cos(heading);
                    }
                    result.Add(new[] { path[index][0] + normalX * distance, path[index][1] + normalY * distance, share });
                }
                if (Math.Abs(mainDistance) < 1e-9 && Math.Abs(sideDistance) < 1e-9)
                    return result;
                // The last point lies exactly on the side layer's edge at the arm's start.
                var last = path[path.Count - 1];
                ArmPoint(ArmDistance(last[0], last[1]), (up ? sideUpEdge : sideDownEdge) + (up ? 1.0 : -1.0) * sideDistance, out var endX, out var endY);
                result[result.Count - 1][0] = endX;
                result[result.Count - 1][1] = endY;
                // A taper kinks off the main edge towards the land side, the side its parallels lie on: they begin under the main band's edge
                // and cross it a little before the corner's start (on a straight main road by mainDistance * tan(kink / 2)). Such a line
                // begins at that crossing, the band's edge running straight up to it, so the outline does not fold back there.
                if (corner.Kind == OmsiRoadPieceCornerKind.Taper && corner.Kink > 0.0 && mainDistance > 1e-9 && Mitre(result, edge + mainDistance, corner, total, out startAlong))
                    return RemoveLoops(result);
                startAlong = corner.Start;
                // The first point lies exactly on the main band's edge.
                Canon(corner.Start, edge + mainDistance, out var startX, out var startY);
                result[0][0] = startX;
                result[0][1] = startY;
                return RemoveLoops(result);
            }

            /// <summary>
            /// Cuts <paramref name="line"/> where it first crosses the main band's edge at <paramref name="level"/> (u) from below: the points
            /// before are dropped, the crossing, exactly on that edge, becomes the first point. False when the line does not start below it.
            /// The crossing's share is its station along the main road from the corner's start, towards the mouth, over the kerb line's
            /// length (negative before the start), so the v of the main road at it follows from the share as at every other point.
            /// </summary>
            private bool Mitre(List<double[]> line, double level, Corner corner, double total, out double along)
            {
                along = 0.0;
                double LevelOf(double x, double y)
                {
                    Curve(x, y, out _, out var u);
                    return u - level;
                }

                if (LevelOf(line[0][0], line[0][1]) >= -1e-9)
                    return false;
                for (var index = 1; index < line.Count; index++)
                {
                    var a = line[index - 1];
                    var b = line[index];
                    if (LevelOf(b[0], b[1]) < 0.0)
                        continue;
                    // On a straight main road u is linear along the segment; in a curve nearly so: bisect.
                    double low = 0.0, high = 1.0;
                    for (var iteration = 0; iteration < 60; iteration++)
                    {
                        var middle = 0.5 * (low + high);
                        if (LevelOf(a[0] + (b[0] - a[0]) * middle, a[1] + (b[1] - a[1]) * middle) < 0.0)
                            low = middle;
                        else
                            high = middle;
                    }
                    Curve(a[0] + (b[0] - a[0]) * high, a[1] + (b[1] - a[1]) * high, out along, out _);
                    Canon(along, level, out var x, out var y);
                    var share = KerbShare(corner, along, total);
                    line.RemoveRange(0, index);
                    line.Insert(0, new[] { x, y, share });
                    return true;
                }
                return false;
            }

            /// <summary>The share along a corner's kerb line of a station on the main road: 0 at the corner's start, negative away from the mouth.</summary>
            private static double KerbShare(Corner corner, double along, double total)
            {
                return (corner.Up ? along - corner.Start : corner.Start - along) / total;
            }

            private static List<double[]> RemoveLoops(List<double[]> line)
            {
                var result = new List<double[]>(line);
                for (var first = 0; first + 1 < result.Count; first++)
                {
                    for (var second = result.Count - 2; second > first + 1; second--)
                    {
                        if (!Intersect(result[first], result[first + 1], result[second], result[second + 1], out var x, out var y, out var share))
                            continue;
                        var shareOf = result[first][2] + (result[first + 1][2] - result[first][2]) * share;
                        result.RemoveRange(first + 1, second - first);
                        result.Insert(first + 1, new[] { x, y, shareOf });
                        break;
                    }
                }
                return result;
            }

            private static bool Intersect(double[] a, double[] b, double[] c, double[] d, out double x, out double y, out double share)
            {
                x = y = share = 0.0;
                double rx = b[0] - a[0], ry = b[1] - a[1], sx = d[0] - c[0], sy = d[1] - c[1];
                var denominator = rx * sy - ry * sx;
                if (Math.Abs(denominator) < 1e-12)
                    return false;
                var t = ((c[0] - a[0]) * sy - (c[1] - a[1]) * sx) / denominator;
                var u = ((c[0] - a[0]) * ry - (c[1] - a[1]) * rx) / denominator;
                if (t <= 1e-9 || t >= 1.0 - 1e-9 || u <= 1e-9 || u >= 1.0 - 1e-9)
                    return false;
                x = a[0] + t * rx;
                y = a[1] + t * ry;
                share = t;
                return true;
            }

            private static double Square(double value) => value * value;

            // ---- Arm ----

            private bool PlaceArm()
            {
                // Ramps begin past everything the corners and the main road's layers put into the arm's corridor.
                rampStart = armStart;
                double corridorLow = sideDownEdge + 0.01, corridorHigh = sideUpEdge - 0.01;
                foreach (var item in pending)
                    if (item.Shape.Role == OmsiRoadPieceShapeRole.MainLayer && item.Shape.Part != OmsiRoadPieceShapePart.Whole)
                        foreach (var point in item.Points)
                        {
                            var offset = ArmOffset(point[0], point[1]);
                            if (offset > corridorLow && offset < corridorHigh)
                                rampStart = Math.Max(rampStart, ArmDistance(point[0], point[1]));
                        }
                var difference = 0.0;
                if (sideSpline != null)
                {
                    difference = sideSpline.Height - frame.OriginHeight;
                    if (Math.Abs(difference) >= RefusedHeightDifference)
                    {
                        Errors.Add("The side road starts " + Metres(Math.Abs(difference)) + (difference > 0 ? " above" : " below") +
                                   " the main road; from " + Metres(RefusedHeightDifference) + " on there is no junction.");
                        return false;
                    }
                    if (Math.Abs(difference) >= WarnedHeightDifference)
                        Warnings.Add("The side road starts " + Metres(Math.Abs(difference)) + (difference > 0 ? " above" : " below") + " the main road; the arm ramps to it.");
                }
                // The rise the arm has to make: from the mouth's level to the side road's carriageway at the port.
                // Without a side spline the side road starts at the port level (below a crossing's, which the arm ramps down from).
                var rise = sideSpline != null ? difference + sideRoadHeight - baseHeight : 0.0;
                // The arm also turns the main road's slope across it into the side road's cant (none without a side spline, see
                // ContinuedSide); the side road's outer edges rise or fall by the difference over the ramp.
                var reach = 0.0;
                foreach (var layer in sideLayers.Layers)
                    reach = Math.Max(reach, Math.Max(Math.Abs(layer.Left), Math.Abs(layer.Right)));
                var twist = 0.0;
                if (reach > 1e-6)
                {
                    ArmPoint(armStart, reach, out var plusX, out var plusY);
                    ArmPoint(armStart, -reach, out var minusX, out var minusY);
                    // As a cant: it lowers the side road's right (t > 0), which lies along n when σ > 0.
                    var mainCant = -sigma * (MainSurface(plusX, plusY) - MainSurface(minusX, minusY)) / (2.0 * reach) * 100.0;
                    var sideCant = sideSpline?.CantStartPercent ?? 0.0;
                    twist = Math.Abs(mainCant - sideCant) / 100.0 * reach;
                }
                var need = Math.Abs(rise) + twist;
                var rampNeeded = need / RampGradient;
                if (mouth.ArmLength.HasValue)
                {
                    armEnd = mouth.ArmLength.Value;
                    if (armEnd < armStart - 1e-6)
                    {
                        Errors.Add("The arm of " + Metres(armEnd) + " is shorter than " +
                                   (crossingReach >= Math.Max(corners[0].ArmDistance, corners[1].ArmDistance) ? "the ramp beyond the crossing" : "its corners") +
                                   " reach along it, " + Metres(armStart) + ".");
                        return false;
                    }
                    var ramp = armEnd - rampStart;
                    // The rise and the twist of the edges both have to fit into the ramp, as for the arm's own length below.
                    if (need > 1e-6 && (ramp <= 1e-6 || need / ramp > RampGradient + 1e-9))
                        Warnings.Add("The arm's ramp of " + Metres(need) + " over " + Metres(Math.Max(0.0, ramp)) + " is steeper than 1 in 10; " +
                                     "an arm of " + Metres(rampStart + rampNeeded) + " would keep it at 1 in 10.");
                }
                else
                    armEnd = Math.Max(armStart + ArmRest, rampStart + Math.Max(ArmRest, rampNeeded));
                if (sideSpline == null)
                    sideSpline = ContinuedSide();
                var arm = new OmsiRoadPieceArmLayout
                {
                    AngleDegrees = mouth.AngleDegrees, Length = armEnd, Start = armStart, RampStart = Math.Min(rampStart, armEnd), HeightDifference = difference
                };
                arm.DirectionX = sigma * ax;
                arm.DirectionY = ay;
                arm.RampGradientPercent = armEnd - rampStart > 1e-6 ? rise / (armEnd - rampStart) * 100.0 : 0.0;
                arm.PortGradientPercent = sideSpline.GradientStartPercent;
                arm.PortCantPercent = sideSpline.CantStartPercent;
                layout.Arm = arm;
                return true;
            }

            /// <summary>
            /// Without a side spline the side road continues the main road's surface: a spline starting at the port with the surface's
            /// height there (less the side carriageway's profile height) and its gradient along the arm, level across: the road the
            /// builder lays from the port has no cant, so a port tilted with the main road's slope would stand above it on one side and
            /// open a step on the other.
            /// </summary>
            private OmsiSplineRecord ContinuedSide()
            {
                ArmPoint(armEnd, 0.0, out var x, out var y);
                const double half = 0.5;
                ArmPoint(armEnd + half, 0.0, out var aheadX, out var aheadY);
                ArmPoint(armEnd - half, 0.0, out var behindX, out var behindY);
                var height = MainSurface(x, y) + baseHeight - sideRoadHeight + frame.OriginHeight;
                var gradient = (MainSurface(aheadX, aheadY) - MainSurface(behindX, behindY)) / (2.0 * half) * 100.0;
                return new OmsiSplineRecord
                {
                    Height = height, EndHeight = height + gradient, GradientStartPercent = gradient, GradientEndPercent = gradient,
                    LengthMeters = 100.0
                };
            }

            private void Arm()
            {
                var distances = new List<double>();
                var count = Math.Max(1, OmsiRoadPieceLayout.StepCount((armEnd - armStart) / Step - 1e-9));
                for (var index = 0; index <= count; index++)
                    distances.Add(armStart + (armEnd - armStart) * index / count);
                foreach (var layer in sideLayers.Layers)
                {
                    double a = sigma * layer.Left, b = sigma * layer.Right;
                    double low = Math.Min(a, b), high = Math.Max(a, b);
                    var line = high - low < 1e-6;
                    var points = new List<double[]>();
                    foreach (var distance in distances)
                    {
                        ArmPoint(distance, low, out var x, out var y);
                        points.Add(new[] { x, y });
                    }
                    if (!line)
                        for (var index = distances.Count - 1; index >= 0; index--)
                        {
                            ArmPoint(distances[index], high, out var x, out var y);
                            points.Add(new[] { x, y });
                        }
                    var height = layer.Height;
                    Add(new OmsiRoadPieceShape { Role = OmsiRoadPieceShapeRole.ArmLayer, Part = OmsiRoadPieceShapePart.Whole, Kind = layer.Kind, LayerIndex = layer.Index },
                        points, line, point => Blended(point[0], point[1], baseHeight + height - sideRoadHeight, height));
                }
            }

            // ---- Mouth surface ----

            private void Mouth()
            {
                var up = corners[0];
                var down = corners[1];
                var points = new List<double[]>();
                foreach (var along in Stations(up.Start, down.Start))
                    points.Add(CurvePoint(along, edge));
                for (var index = 1; index < down.Path.Count; index++)
                    points.Add(new[] { down.Path[index][0], down.Path[index][1] });
                if (armStart - down.ArmDistance > 1e-6)
                    foreach (var distance in Stations(down.ArmDistance, armStart))
                    {
                        if (distance <= down.ArmDistance + 1e-9)
                            continue;
                        ArmPoint(distance, sideDownEdge, out var x, out var y);
                        points.Add(new[] { x, y });
                    }
                if (armStart - up.ArmDistance > 1e-6)
                    foreach (var distance in Stations(armStart, up.ArmDistance))
                    {
                        if (distance <= up.ArmDistance + 1e-9)
                            continue;
                        ArmPoint(distance, sideUpEdge, out var x, out var y);
                        points.Add(new[] { x, y });
                    }
                for (var index = up.Path.Count - 1; index >= 1; index--)
                    points.Add(new[] { up.Path[index][0], up.Path[index][1] });
                var shape = new OmsiRoadPieceShape { Role = OmsiRoadPieceShapeRole.MouthSurface, Part = OmsiRoadPieceShapePart.Whole, Kind = OmsiLayerKind.Carriageway };
                Add(shape, points, false, point => Level(point[0], point[1]));
                layout.MouthSurface = shape;
            }

            // ---- Heights ----

            private Func<double[], double> MainHeight(double layerHeight)
            {
                return point =>
                {
                    Curve(point[0], point[1], out var along, out var u);
                    return frame.SurfaceHeight(along + mouthStation, sigma * u) + layerHeight;
                };
            }

            private double MainSurface(double x, double y)
            {
                Curve(x, y, out var along, out var u);
                return frame.SurfaceHeight(along + mouthStation, sigma * u);
            }

            /// <summary>
            /// The height of a point in the mouth or the arm: the main road's surface plus <paramref name="mainLayer"/>, blending over the
            /// ramp into the side road's surface plus <paramref name="sideLayer"/>, which it reaches exactly at the port.
            /// </summary>
            private double Blended(double x, double y, double mainLayer, double sideLayer)
            {
                var main = MainSurface(x, y) + mainLayer;
                var distance = ArmDistance(x, y);
                double share;
                if (distance >= armEnd - 1e-9)
                    share = 1.0;
                else if (distance <= rampStart)
                    return main;
                else
                    share = Smooth((distance - rampStart) / (armEnd - rampStart));
                var side = sideSpline.SurfaceHeightAt(distance - armEnd, sigma * ArmOffset(x, y), sideHalfCant) - frame.OriginHeight + sideLayer;
                return main + (side - main) * share;
            }

            // ---- Output ----

            private sealed class Pending
            {
                public OmsiRoadPieceShape Shape;
                public List<double[]> Points;
                public bool Line;
                public Func<double[], double> Height;
            }

            private void Add(OmsiRoadPieceShape shape, List<double[]> points, bool line, Func<double[], double> height)
            {
                var cleaned = new List<double[]>();
                foreach (var point in points)
                {
                    if (cleaned.Count > 0)
                    {
                        var last = cleaned[cleaned.Count - 1];
                        if (Math.Abs(last[0] - point[0]) < 1e-7 && Math.Abs(last[1] - point[1]) < 1e-7)
                            continue;
                    }
                    cleaned.Add(point);
                }
                if (!line && cleaned.Count > 3)
                {
                    var first = cleaned[0];
                    var last = cleaned[cleaned.Count - 1];
                    if (Math.Abs(last[0] - first[0]) < 1e-7 && Math.Abs(last[1] - first[1]) < 1e-7)
                        cleaned.RemoveAt(cleaned.Count - 1);
                }
                if (cleaned.Count < (line ? 2 : 3))
                    return;
                shape.IsLine = line;
                pending.Add(new Pending { Shape = shape, Points = cleaned, Line = line, Height = height });
            }

            private void Finish()
            {
                foreach (var item in pending)
                {
                    foreach (var point in item.Points)
                    {
                        Curve(point[0], point[1], out var along, out var u);
                        item.Shape.Points.Add(new OmsiPiecePoint(along + mouthStation, sigma * u, sigma * (point[0] - edge), point[1], item.Height(point)));
                    }
                    if (!item.Line && SignedArea(item.Shape.Points) < 0.0)
                        item.Shape.Points.Reverse();
                    layout.Shapes.Add(item.Shape);
                    if (!item.Line && !IsSimple(item.Shape.Points))
                        Errors.Add("The outline of " + Describe(item.Shape) + " crosses itself; the corners overlap or reach too far.");
                }
                foreach (var corner in corners)
                {
                    var built = new OmsiRoadPieceCornerLayout
                    {
                        Upstream = corner.Up, InteriorAngleDegrees = corner.InteriorDegrees, Radius = corner.Radius, Flare = corner.Flare,
                        FlareRadius = corner.FlareRadius, KinkDegrees = corner.Kink * 180.0 / Math.PI, Kind = corner.Kind, MainStation = corner.Start + mouthStation, ArmDistance = corner.ArmDistance
                    };
                    foreach (var point in corner.Path)
                    {
                        Curve(point[0], point[1], out var along, out var u);
                        built.Curve.Add(new OmsiPiecePoint(along + mouthStation, sigma * u, sigma * (point[0] - edge), point[1],
                            Level(point[0], point[1])));
                        // Mirror the heading with the plan: a direction (cos, sin) becomes (σ·cos, sin).
                        built.Headings.Add(Math.Atan2(Math.Sin(point[2]), sigma * Math.Cos(point[2])));
                    }
                    layout.Corners.Add(built);
                }
                var arm = layout.Arm;
                ArmPoint(armEnd, 0.0, out var portX, out var portY);
                Curve(portX, portY, out var portAlong, out var portU);
                var portHeight = sideSpline.HeightAt(0.0) - frame.OriginHeight;
                arm.Port = new OmsiPiecePoint(portAlong + mouthStation, sigma * portU, sigma * (portX - edge), portY, portHeight);
                frame.ToTile(arm.Port.X, arm.Port.Y, out var tileX, out var tileY);
                arm.PortTileX = tileX;
                arm.PortTileY = tileY;
                arm.PortHeight = portHeight + frame.OriginHeight;
                arm.PortHeadingRadians = frame.OriginHeadingRadians + Math.Atan2(sigma * ax, ay);
                var edges = new SortedSet<double>();
                foreach (var layer in sideLayers.Layers)
                {
                    edges.Add(layer.Left);
                    edges.Add(layer.Right);
                }
                foreach (var t in edges)
                {
                    var offset = sigma * t;
                    ArmPoint(armEnd, offset, out var x, out var y);
                    Curve(x, y, out var along, out var u);
                    var height = SideHeightAt(t);
                    arm.PortSection.Add(new OmsiPiecePoint(along + mouthStation, sigma * u, sigma * (x - edge), y,
                        Blended(x, y, baseHeight + height - sideRoadHeight, height)));
                }
                if (layout.MouthSurface != null)
                    layout.MouthTriangles.AddRange(OrientedTriangles(layout.MouthSurface.Points));
            }

            /// <summary>The side profile's height at a t: the highest layer touching it (kerbs give their top).</summary>
            private double SideHeightAt(double t)
            {
                var height = double.MinValue;
                foreach (var layer in sideLayers.Layers)
                    if (t >= layer.Left - 1e-9 && t <= layer.Right + 1e-9)
                        height = Math.Max(height, layer.Height);
                return height == double.MinValue ? sideRoadHeight : height;
            }

            private static List<int[]> OrientedTriangles(List<OmsiPiecePoint> ring)
            {
                var triangles = Triangulate(ring);
                foreach (var triangle in triangles)
                {
                    var a = ring[triangle[0]];
                    var b = ring[triangle[1]];
                    var c = ring[triangle[2]];
                    if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) < 0.0)
                    {
                        var swap = triangle[1];
                        triangle[1] = triangle[2];
                        triangle[2] = swap;
                    }
                }
                return triangles;
            }

            private static string Describe(OmsiRoadPieceShape shape)
            {
                if (shape.Role == OmsiRoadPieceShapeRole.MouthSurface)
                    return "the mouth's surface";
                return (shape.Role == OmsiRoadPieceShapeRole.ArmLayer ? "the side road's layer " : "the main road's layer ") +
                       shape.LayerIndex.ToString(CultureInfo.InvariantCulture) + " (" + OmsiCrossSectionLayers.Word(shape.Kind) + ")";
            }

            private static string Metres(double value)
            {
                return OmsiNumberFormat.Format(Math.Round(value, 2)) + " m";
            }

            private static string Degrees(double value)
            {
                return OmsiNumberFormat.Format(Math.Round(value, 1)) + "°";
            }
        }
    }
}
