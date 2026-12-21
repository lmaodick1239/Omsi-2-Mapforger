using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>Why a placed road piece cannot be reshaped (ADR 106, G1), for a front end to name in its own language; the English text stays in the problem.</summary>
    public enum OmsiRoadPieceReshapeProblem
    {
        None,

        /// <summary>The object is no road piece of OMSI MapWorks, or its file cannot be read.</summary>
        NotAPiece,

        /// <summary>The piece was made by a newer version; shown, not changed.</summary>
        ReadOnly,

        /// <summary>The piece has no mouth.</summary>
        NoMouth,

        /// <summary>A profile is not in the installation; the detail is its path.</summary>
        ProfileMissing,

        /// <summary>The angle is not a number or lies outside <see cref="OmsiRoadPieceMouth.MinimumAngle"/> to <see cref="OmsiRoadPieceMouth.MaximumAngle"/>; the detail is the angle.</summary>
        AngleOutOfRange,

        /// <summary>The piece cannot be laid out with the change, such as a corner reaching past the piece's end; the detail is the layout's findings (English).</summary>
        CannotLayOut,

        /// <summary>The changed piece was laid out but cannot be built or is not valid; the detail is the finding (English).</summary>
        CannotBuild,

        /// <summary>The side road on the port ends too near the junction to be led to the new port.</summary>
        SideRoadTooShort,

        /// <summary>No piece leads the side road to the new port without a kink; the detail is the road planner's finding (English).</summary>
        SideRoadCannotBeLed,

        /// <summary>
        /// The station is not a number or does not lie inside the piece, between 0 m and its length (G2); the detail is the station asked
        /// for, as the inspector shows numbers. A station inside the piece whose corners reach past its ends is <see cref="CannotLayOut"/>.
        /// </summary>
        StationOutOfRange,

        /// <summary>
        /// The mouth moved so far that the object's origin (at the mouth, on the main carriageway's edge) would lie in another tile-sized cell
        /// than it lies in now; objects do not change their tile this way (G2, owner's decision). A piece whose origin already lies outside its
        /// tile (the insertion leaves it there when the tile of its origin is not part of the map) may move within the cell it stands in. The
        /// detail is the cell the origin would lie in, as "x y".
        /// </summary>
        TileChange
    }

    /// <summary>
    /// What changing the angle of a placed road piece's mouth would do (ADR 106, G1): the piece laid out (and, for the full plan, built) with
    /// the new angle, its new port in world metres, and how the side road on the old port is cut back and led to the new one. Nothing is
    /// written for it; <see cref="OmsiMapSession.ReshapeRoadPiece"/> puts it in place.
    /// </summary>
    public sealed class OmsiRoadPieceReshapePlan
    {
        internal OmsiRoadPieceReshapePlan(OmsiRoadPieceReshape source)
        {
            Source = source;
        }

        /// <summary>The preparation the plan was made from; <see cref="OmsiMapSession.ReshapeRoadPiece"/> takes only plans of the preparation it is given.</summary>
        internal OmsiRoadPieceReshape Source { get; }

        /// <summary>The angle asked for, in degrees.</summary>
        public double AngleDegrees { get; internal set; }

        /// <summary>The mouth's station asked for, in metres from the piece's start (G2); the placed one when none was asked for.</summary>
        public double Station { get; internal set; }

        /// <summary>How far the mouth moves along the main road: the station asked for less the placed one (negative towards the piece's start).</summary>
        public double StationShiftMeters { get; internal set; }

        /// <summary>True for a preview: laid out only, without the piece's meshes, files and paths (<see cref="Model"/> is null); cannot be applied.</summary>
        public bool IsPreview { get; internal set; }

        /// <summary>True when the angle and station are those of the placed piece: nothing to change.</summary>
        public bool IsUnchanged { get; internal set; }

        /// <summary>
        /// Where the object stands after the change, in the tile it stands in now (<see cref="OmsiRoadPieceReshape.Tile"/>; it never changes
        /// its tile, <see cref="OmsiRoadPieceReshapeProblem.TileChange"/>): tile-local east and north, absolute height, heading, pitch and bank.
        /// Its origin lies at the mouth on the main carriageway's edge, so moving the mouth moves and turns it along the main road as inserting
        /// the piece there would place it; the angle alone does not. Also set for a plan refused for its layout
        /// (<see cref="OmsiRoadPieceReshapeProblem.CannotLayOut"/>, when its frame was made) or for <see cref="OmsiRoadPieceReshapeProblem.TileChange"/>
        /// (tile-local values then lie outside the tile), so <see cref="ToWorld"/> draws its outline where the object would stand; as placed
        /// where the plan did not get that far.
        /// </summary>
        public double LocalX { get; internal set; }

        public double LocalY { get; internal set; }
        public double Height { get; internal set; }
        public double HeadingDegrees { get; internal set; }
        public double PitchDegrees { get; internal set; }
        public double BankDegrees { get; internal set; }

        /// <summary>True when the object moves or turns (the station changes); <see cref="OmsiMapSession.ReshapeRoadPiece"/> then writes its new place in the same step.</summary>
        public bool ObjectMoves { get; internal set; }

        /// <summary>
        /// Free marking points (their keys) on the main road's arms that keep their place on the road while the mouth moves, and so come to
        /// lie in the new mouth (between its corners, beyond the main carriageway's edge on the mouth's side), off the piece, or, having lain in
        /// the placed mouth, on the kerb or footway it leaves behind. They stay in
        /// the piece's file; each also has a warning. Empty when none does, or the station does not change.
        /// </summary>
        public List<string> DisplacedMarkingPoints { get; } = new List<string>();

        /// <summary>
        /// The world position (east, north) of a point of <see cref="Layout"/> (in the object's frame) once the object stands where the plan
        /// puts it (<see cref="LocalX"/> to <see cref="BankDegrees"/>), for drawing a preview: where the station changes, the layout's frame
        /// moves with the object, so <see cref="OmsiRoadPieceReshape.PieceToWorld"/> with the placed object would draw it at the old place.
        /// </summary>
        public OmsiMapPoint ToWorld(OmsiPiecePoint point)
        {
            return OmsiRoadPieceReshape.PieceToWorld(point, Source.Tile, LocalX, LocalY, HeadingDegrees, PitchDegrees, BankDegrees, Source.Summary.TileSizeMeters);
        }

        /// <summary>The definition with the new angle (and arm length), as the piece's file will hold it; null when not reached.</summary>
        public OmsiRoadPieceDefinition Edited { get; internal set; }

        /// <summary>The changed piece's layout (outline, corners, arm and port) in the object's frame; null when it could not be laid out.</summary>
        public OmsiRoadPieceLayout Layout { get; internal set; }

        /// <summary>The changed piece built (full plan only); null for a preview or when it could not be built.</summary>
        public OmsiRoadPieceModel Model { get; internal set; }

        /// <summary>The port now (from the placed object file) and where it moves, in world metres.</summary>
        public OmsiJunctionPort PortBefore { get; internal set; }

        public OmsiJunctionPort Port { get; internal set; }

        /// <summary>How far the port moves in plan and height, and by how many degrees it turns.</summary>
        public double PortShiftMeters { get; internal set; }

        public double PortTurnDegrees { get; internal set; }

        /// <summary>The arm's length in the changed piece, and whether it was made longer than the placed piece's fixed length to fit the new angle.</summary>
        public double ArmLength { get; internal set; }

        public bool ArmLengthened { get; internal set; }

        /// <summary>How the side road is cut back and led to the new port; null when no side road is joined to the port (only the piece changes).</summary>
        public OmsiJunctionRoadLead Lead { get; internal set; }

        /// <summary>How far along the side road it is cut back, from the old port; 0 without a side road.</summary>
        public double CutMeters => Lead?.CutMeters ?? 0.0;

        /// <summary>The findings of the layout (and build) and of the piece leading the side road, in English.</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Why the change cannot be made, or null (English).</summary>
        public string Problem { get; internal set; }

        public OmsiRoadPieceReshapeProblem ProblemKind { get; internal set; }

        /// <summary>What the kind needs to be said: an angle, a station, a profile path or findings; empty when there is none.</summary>
        public string ProblemDetail { get; internal set; } = string.Empty;

        public bool HasErrors => Problem != null;

        /// <summary>True for a full plan that can be put in place.</summary>
        public bool CanApply => Problem == null && !IsUnchanged && !IsPreview && Model != null && Model.IsBuilt;
    }

    /// <summary>The angles a placed road piece can be laid out with at its length (<see cref="OmsiRoadPieceReshape.AngleLimits"/>), in degrees.</summary>
    public sealed class OmsiRoadPieceAngleLimits
    {
        internal OmsiRoadPieceAngleLimits(double minimum, double maximum, bool placedAngleLaysOut)
        {
            MinimumDegrees = minimum;
            MaximumDegrees = maximum;
            PlacedAngleLaysOut = placedAngleLaysOut;
        }

        /// <summary>
        /// False when the piece cannot even be laid out with its placed angle (such as after its profile changed in the installation): both
        /// limits are then the placed angle, so a handle kept within them does not move. A plan may still find another angle that lays out.
        /// </summary>
        public bool PlacedAngleLaysOut { get; }

        /// <summary>The most acute angle that lays out, at least <see cref="OmsiRoadPieceMouth.MinimumAngle"/>.</summary>
        public double MinimumDegrees { get; }

        /// <summary>The most obtuse angle that lays out, at most <see cref="OmsiRoadPieceMouth.MaximumAngle"/>.</summary>
        public double MaximumDegrees { get; }

        /// <summary>An angle kept within the limits.</summary>
        public double Clamp(double degrees)
        {
            return Math.Max(MinimumDegrees, Math.Min(MaximumDegrees, degrees));
        }
    }

    /// <summary>
    /// The stations a placed road piece's mouth can be moved to at one angle (<see cref="OmsiRoadPieceReshape.StationLimits"/>), in metres
    /// from the piece's start (ADR 106, G2).
    /// </summary>
    public sealed class OmsiRoadPieceStationLimits
    {
        internal OmsiRoadPieceStationLimits(double angle, double minimum, double maximum, bool placedStationLaysOut)
        {
            AngleDegrees = angle;
            MinimumStation = minimum;
            MaximumStation = maximum;
            PlacedStationLaysOut = placedStationLaysOut;
        }

        /// <summary>The angle the limits were found for.</summary>
        public double AngleDegrees { get; }

        /// <summary>
        /// False when the piece cannot be laid out at the placed station with this angle (such as an angle beyond its limits, or a profile
        /// changed in the installation): both limits are then the placed station, so a handle kept within them does not move.
        /// </summary>
        public bool PlacedStationLaysOut { get; }

        /// <summary>The station nearest the piece's start that lays out.</summary>
        public double MinimumStation { get; }

        /// <summary>The station nearest the piece's end that lays out.</summary>
        public double MaximumStation { get; }

        /// <summary>A station kept within the limits.</summary>
        public double Clamp(double station)
        {
            return Math.Max(MinimumStation, Math.Min(MaximumStation, station));
        }
    }

    /// <summary>
    /// Changes the shape of a placed road piece (ADR 106, G1: the angle of its mouth; G2: its station, where the mouth lies along the piece)
    /// and leads the side road to the moved port, as the arm handles of a star junction do (<see cref="OmsiJunctionRebuild"/>): the side road
    /// is cut far enough beyond the new port and a short piece of its profile closes the gap without a kink. The piece's ends stay where they
    /// are on the main road. The object's origin lies at the mouth's station on the main carriageway's edge (<see cref="OmsiRoadPieceFrame"/>):
    /// a new angle leaves it where it stands, a new station moves and turns it along the main road. Prepared once (for a drag: when it
    /// starts), then planned as often as needed: <see cref="PlanPreview"/> only lays the piece out (for every pointer move),
    /// <see cref="Plan"/> builds it to be put in place.
    /// </summary>
    public sealed class OmsiRoadPieceReshape
    {
        /// <summary>The port index among the piece's connection points (start, end, port).</summary>
        private const int PortIndex = 2;

        private readonly byte[] mainSli;
        private readonly byte[] sideSli;
        private readonly Func<string, byte[]> readFile;
        private readonly string friendlyName;

        private OmsiRoadPieceReshape(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, Func<string, byte[]> readFile, string friendlyName,
            byte[] mainSli, byte[] sideSli)
        {
            Summary = summary;
            Tile = tile;
            Piece = piece;
            AssetPath = piece.AssetPath;
            this.readFile = readFile;
            this.friendlyName = friendlyName;
            this.mainSli = mainSli;
            this.sideSli = sideSli;
            placed = new[] { piece.LocalX, piece.LocalY, piece.Height, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees };
        }

        /// <summary>Where the object stood when prepared: local x, y, height, heading, pitch, bank.</summary>
        private readonly double[] placed;

        /// <summary>True while the object stands where it stood when prepared and has the same file, so the plans still fit it.</summary>
        internal bool StillPlaced
        {
            get
            {
                var now = new[] { Piece.LocalX, Piece.LocalY, Piece.Height, Piece.HeadingDegrees, Piece.PitchDegrees, Piece.BankDegrees };
                for (var index = 0; index < now.Length; index++)
                    if (Math.Abs(now[index] - placed[index]) > 1e-9)
                        return false;
                return string.Equals(Piece.AssetPath, AssetPath, StringComparison.OrdinalIgnoreCase);
            }
        }

        public OmsiMapSummary Summary { get; }
        public OmsiTileSummary Tile { get; }
        public OmsiObjectRecord Piece { get; }

        /// <summary>The piece's object file when prepared; a piece with another file since must be prepared again.</summary>
        public string AssetPath { get; }

        /// <summary>The definition the placed piece's file holds; null when it cannot be read.</summary>
        public OmsiRoadPieceDefinition Stored { get; private set; }

        /// <summary>The port as the placed object's file has it, in world metres; null when the piece cannot be reshaped.</summary>
        public OmsiJunctionPort Port { get; private set; }

        /// <summary>The free spline end joined to the port (within <see cref="OmsiRoadPieceEditing.PortSearchMeters"/>, facing into the piece), or null.</summary>
        public OmsiSplineEnd SideEnd { get; private set; }

        /// <summary>A copy of the side road's spline on the port when prepared, to tell whether it changed since.</summary>
        internal OmsiSplineRecord SideSplineWhenPrepared { get; private set; }

        /// <summary>
        /// True once a plan of this preparation was put in place: the map has changed under it, and even after undoing that step it is
        /// prepared again (<see cref="OmsiMapSession.ReshapeRoadPiece"/> refuses it).
        /// </summary>
        public bool IsSpent { get; internal set; }

        /// <summary>
        /// The workspace's <see cref="OmsiMapWorkspace.WriteCount"/> when prepared through <see cref="OmsiMapSession.PrepareRoadPieceReshape"/>, or
        /// null: any save, revert or undo since then makes the preparation stale.
        /// </summary>
        internal int? WorkspaceWrites { get; set; }

        /// <summary>The mouth's angle and station as placed.</summary>
        public double AngleDegrees => Stored?.Mouths.Count > 0 ? Stored.Mouths[0].AngleDegrees : 0.0;

        public double Station => Stored?.Mouths.Count > 0 ? Stored.Mouths[0].Station : 0.0;

        /// <summary>Why the piece cannot be reshaped at all, or null; every plan then carries it.</summary>
        public string Problem { get; private set; }

        public OmsiRoadPieceReshapeProblem ProblemKind { get; private set; }
        public string ProblemDetail { get; private set; } = string.Empty;

        public bool CanReshape => Problem == null;

        /// <summary>Findings when prepared, such as a side road that does not meet the port exactly (it is led anew either way).</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>
        /// Reads a placed road piece and finds the side road on its port. Never null: a piece that cannot be reshaped carries the reason in
        /// <see cref="Problem"/>.
        /// </summary>
        /// <param name="readFile">Reads a file by its path relative to the installation (the piece's .sco, profiles, textures); null when it is missing.</param>
        /// <param name="friendlyName">The name the piece's file is written with, or null, as <see cref="OmsiRoadPieceEditing.Plan"/> takes it.</param>
        public static OmsiRoadPieceReshape Prepare(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, Func<string, byte[]> readFile,
            string friendlyName = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (piece == null)
                throw new ArgumentNullException(nameof(piece));
            if (readFile == null)
                throw new ArgumentNullException(nameof(readFile));
            var scoBytes = readFile(piece.AssetPath);
            var stored = OmsiRoadPieceEditing.Read(scoBytes);
            if (stored == null)
            {
                var refused = new OmsiRoadPieceReshape(summary, tile, piece, readFile, friendlyName, null, null);
                refused.Fail(OmsiRoadPieceReshapeProblem.NotAPiece, "Object " + Int(piece.Id) + " is no road piece of OMSI MapWorks, or its file cannot be read.",
                    string.Empty);
                return refused;
            }
            var check = new OmsiRoadPieceEdit { Stored = stored };
            OmsiRoadPieceEditing.CanBuild(stored, readFile, check, out var mainSli, out var sideSli);
            var reshape = new OmsiRoadPieceReshape(summary, tile, piece, readFile, friendlyName, mainSli, sideSli) { Stored = stored };
            if (check.Problem != null)
            {
                reshape.Fail(KindOf(check.ProblemKind), check.Problem, check.ProblemDetail);
                return reshape;
            }
            // The port as the map has it: the placed file's third connection point, where the side road was joined.
            var helpers = OmsiSceneryObject.Parse(scoBytes).SplineHelpers;
            if (helpers.Count <= PortIndex)
            {
                reshape.Fail(OmsiRoadPieceReshapeProblem.NotAPiece, "The file of road piece " + Int(piece.Id) + " has no port.", string.Empty);
                return reshape;
            }
            reshape.Port = Place(summary, tile, piece, helpers[PortIndex]);
            reshape.SideEnd = FindSideEnd(summary, reshape.Port, out var offset, out var rise, out var turn, out var matches);
            if (reshape.SideEnd != null)
            {
                reshape.SideSplineWhenPrepared = Copy(reshape.SideEnd.Spline);
                if (matches > 1)
                    reshape.Warnings.Add(Int(matches) + " free road ends meet the port of road piece " + Int(piece.Id) + "; only the nearest, spline " +
                                         Int(reshape.SideEnd.Spline.Id) + ", is led to the new port.");
                if (offset > OmsiRoadPieceEditing.PortMatchMeters || Math.Abs(rise) > OmsiRoadPieceEditing.PortMatchMeters || turn > OmsiRoadPieceEditing.PortMatchDegrees)
                    reshape.Warnings.Add("Spline " + Int(reshape.SideEnd.Spline.Id) + " does not meet the port exactly (" + Format(offset) + " m off, " + Format(rise) +
                                         " m in height, " + Format(turn) + "° turned); it is led to the new port anew.");
            }
            return reshape;
        }

        /// <summary>
        /// The piece with a new angle and/or a new station of its mouth, laid out only: outline, arm, port, the object's new place and the lead
        /// of the side road, for a preview while a handle is dragged. <see cref="OmsiRoadPieceReshapePlan.CanApply"/> stays false; plan with
        /// <see cref="Plan"/> to put it in place.
        /// </summary>
        /// <param name="station">
        /// The mouth's new station in metres from the piece's start, inside the piece (G2); null keeps the placed one. The piece's ends stay where
        /// they are on the main road; the object, whose origin lies at the mouth, moves and turns along the main road with it.
        /// </param>
        /// <param name="angleDegrees">The new angle between the main road's direction and the side road, 20° to 160°; null keeps the placed one.</param>
        public OmsiRoadPieceReshapePlan PlanPreview(double? station, double? angleDegrees)
        {
            return Plan(station, angleDegrees, true);
        }

        /// <summary>
        /// The piece with a new angle and/or station, built to be put in place with <see cref="OmsiMapSession.ReshapeRoadPiece"/>: as
        /// <see cref="PlanPreview"/>, plus the piece's meshes, files and paths. A placed piece with an automatic arm length keeps it automatic;
        /// a fixed one is kept, or lengthened to what the new angle needs (with a warning). Free marking points on the main road's arms keep
        /// their place on the road; those on the side arm move with the mouth (<see cref="OmsiRoadPieceReshapePlan.DisplacedMarkingPoints"/>).
        /// </summary>
        public OmsiRoadPieceReshapePlan Plan(double? station, double? angleDegrees)
        {
            return Plan(station, angleDegrees, false);
        }

        private OmsiRoadPieceReshapePlan Plan(double? station, double? angleDegrees, bool preview)
        {
            var plan = new OmsiRoadPieceReshapePlan(this)
            {
                IsPreview = preview, PortBefore = Port, Station = station ?? Station, AngleDegrees = angleDegrees ?? AngleDegrees, LocalX = Piece.LocalX,
                LocalY = Piece.LocalY, Height = Piece.Height, HeadingDegrees = Piece.HeadingDegrees, PitchDegrees = Piece.PitchDegrees, BankDegrees = Piece.BankDegrees
            };
            if (!CanReshape)
                return Fail(plan, ProblemKind, Problem, ProblemDetail);
            plan.Warnings.AddRange(Warnings);
            var asked = plan.Station;
            if (double.IsNaN(asked) || double.IsInfinity(asked) || asked <= 0.0 || asked >= Stored.Length)
                return Fail(plan, OmsiRoadPieceReshapeProblem.StationOutOfRange,
                    "The mouth must lie inside the piece, between 0 m and " + Format(Stored.Length) + " m, not at " + Format(asked) + " m.", Format(asked));
            var angle = plan.AngleDegrees;
            if (double.IsNaN(angle) || double.IsInfinity(angle) || angle < OmsiRoadPieceMouth.MinimumAngle - 1e-9 || angle > OmsiRoadPieceMouth.MaximumAngle + 1e-9)
                return Fail(plan, OmsiRoadPieceReshapeProblem.AngleOutOfRange,
                    "The mouth's angle must lie between " + Format(OmsiRoadPieceMouth.MinimumAngle) + "° and " + Format(OmsiRoadPieceMouth.MaximumAngle) + "°, not " +
                    Format(angle) + "°.", Format(angle));
            var moves = Math.Abs(asked - Station) > StationTolerance;
            var newStation = moves ? asked : Station;
            plan.Station = newStation;
            plan.StationShiftMeters = newStation - Station;
            if (!moves && Math.Abs(angle - AngleDegrees) < 1e-6)
            {
                plan.IsUnchanged = true;
                plan.Port = Port;
                // A preview back at the placed angle still shows the piece's outline (the layout of the angle it has).
                if (preview)
                {
                    var placedLayout = LayOutAt(AngleDegrees, Station, out _, out var placedInvalid, out _);
                    if (placedInvalid == null && placedLayout.IsBuilt)
                        plan.Layout = placedLayout;
                }
                return plan;
            }

            var layout = LayOutAt(angle, newStation, out var edited, out var invalid, out var lengthenedFrom);
            if (invalid != null)
                return Fail(plan, OmsiRoadPieceReshapeProblem.CannotBuild, invalid, invalid);
            if (!layout.IsBuilt)
            {
                // The outline of a refused layout is still drawn where the object would stand (ToWorld), when its frame was made.
                if (moves && layout.Frame != null)
                    MoveObject(plan, layout.Frame);
                plan.ObjectMoves = false;
                return FailLayout(plan, layout);
            }
            var mouth = edited.Mouths[0];
            if (lengthenedFrom.HasValue)
            {
                plan.ArmLengthened = true;
                plan.Warnings.Add("The arm is lengthened from " + Format(lengthenedFrom.Value) + " m to " + Format(layout.Arm.Length) + " m for the new angle.");
            }
            plan.Edited = edited;
            plan.Layout = layout;
            plan.ArmLength = layout.Arm.Length;
            if (moves)
            {
                // The object stands at the mouth on the main carriageway's edge: it goes where the frame at the new station has its origin, turned
                // as the main road runs there, with the piece's ends where they are.
                MoveObject(plan, layout.Frame);
                if (plan.HasErrors)
                    return plan;
                CheckMarkingPoints(plan, edited, layout);
            }
            plan.Port = Place(Summary, Tile, Piece, plan.LocalX, plan.LocalY, plan.Height, plan.HeadingDegrees, plan.PitchDegrees, plan.BankDegrees,
                PortHelper(layout, mouth.ProfilePath));
            var dx = plan.Port.Position.X - Port.Position.X;
            var dy = plan.Port.Position.Y - Port.Position.Y;
            var dh = plan.Port.Height - Port.Height;
            plan.PortShiftMeters = Math.Sqrt(dx * dx + dy * dy + dh * dh);
            plan.PortTurnDegrees = Math.Abs(OmsiRoadPlanner.Normalize(plan.Port.OutwardHeadingDegrees - Port.OutwardHeadingDegrees));

            if (SideEnd != null)
            {
                var lead = OmsiJunctionRebuild.Lead(Summary, PortIndex, SideEnd, plan.Port);
                if (lead == null)
                    return Fail(plan, OmsiRoadPieceReshapeProblem.SideRoadTooShort,
                        "Road " + Int(SideEnd.Spline.Id) + " ends too near the junction to be led to the new port.", string.Empty);
                plan.Lead = lead;
                foreach (var issue in lead.Piece.Issues)
                {
                    if (issue.Severity != OmsiRoadIssueSeverity.Error)
                        continue;
                    return Fail(plan, OmsiRoadPieceReshapeProblem.SideRoadCannotBeLed, "Road " + Int(SideEnd.Spline.Id) + " cannot be led to the new port: " + issue.Message,
                        issue.Message);
                }
                foreach (var issue in lead.Piece.Issues)
                    if (issue.Severity == OmsiRoadIssueSeverity.Warning)
                        plan.Warnings.Add(issue.Message);
            }

            if (preview)
            {
                plan.Warnings.AddRange(layout.Warnings);
                return plan;
            }
            // Built as Plan builds a changed piece: as a section of its own, its file keeping the stations of the spline it was cut from.
            var edit = new OmsiRoadPieceEdit { Stored = Stored };
            if (!OmsiRoadPieceEditing.Validated(edit, edited) ||
                !OmsiRoadPieceEditing.BuildEdited(edit, Stored, edited, OmsiRoadPieceEditing.Local(OmsiRoadPieceEditing.Copy(edited)), mainSli, sideSli, readFile,
                    friendlyName))
                return Fail(plan, OmsiRoadPieceReshapeProblem.CannotBuild, edit.Problem, edit.ProblemDetail);
            plan.Model = edit.Model;
            plan.Layout = edit.Model.Layout;
            plan.Warnings.AddRange(edit.Model.Warnings);
            return plan;
        }

        /// <summary>
        /// The angles the piece can be laid out with as it is placed, from the placed angle outwards: the piece keeps its length on the main
        /// road, so its corners must stay within it, and a more acute or more obtuse mouth soon needs more road than the piece has
        /// (<see cref="OmsiRoadPieceReshapePlan.ProblemKind"/> <see cref="OmsiRoadPieceReshapeProblem.CannotLayOut"/>). Found with
        /// <see cref="GuidedLimit"/>: a first layout <see cref="AngleLimitSearchStep"/> from the placed angle, then the angle where the room the
        /// corners leave to the piece's ends runs out, each verified by a layout, down to <see cref="AngleLimitPrecision"/>; worked out once and
        /// kept. The side road is not looked at: whether it can be led to the port is up to each plan. Null when the piece cannot be reshaped
        /// at all.
        /// <para>
        /// The angles that lay out are taken to form one range around the placed angle. A gap (an angle in between that does not lay out) is
        /// not looked for here; the plan for such an angle finds it and is refused with <see cref="OmsiRoadPieceReshapeProblem.CannotLayOut"/>.
        /// When the placed angle itself does not lay out, both limits are the placed angle and
        /// <see cref="OmsiRoadPieceAngleLimits.PlacedAngleLaysOut"/> is false.
        /// </para>
        /// </summary>
        public OmsiRoadPieceAngleLimits AngleLimits()
        {
            if (!CanReshape)
                return null;
            if (angleLimits != null)
                return angleLimits;
            var placed = Probe(AngleDegrees, Station, false);
            if (!placed.Fits)
                angleLimits = new OmsiRoadPieceAngleLimits(AngleDegrees, AngleDegrees, false);
            else
            {
                LimitProbe At(double angle) => Probe(angle, Station, false);
                double Room(LimitProbe probe) => Math.Min(probe.Before, probe.After);
                angleLimits = new OmsiRoadPieceAngleLimits(
                    GuidedLimit(AngleDegrees, placed, OmsiRoadPieceMouth.MinimumAngle, AngleLimitSearchStep, AngleLimitPrecision, At, Room),
                    GuidedLimit(AngleDegrees, placed, OmsiRoadPieceMouth.MaximumAngle, AngleLimitSearchStep, AngleLimitPrecision, At, Room), true);
            }
            return angleLimits;
        }

        /// <summary>How closely <see cref="AngleLimits"/> finds where the layout starts to fail, in degrees.</summary>
        public const double AngleLimitPrecision = 0.1;

        /// <summary>How far from the placed angle <see cref="AngleLimits"/> lays the piece out first, in degrees (and the step of <see cref="SearchLimits"/>'s default).</summary>
        public const double AngleLimitSearchStep = 5.0;

        private OmsiRoadPieceAngleLimits angleLimits;

        /// <summary>How many layouts this preparation made so far (for tests of how much the limits cost).</summary>
        internal int LayoutCount { get; private set; }

        /// <summary>
        /// The angle limits searched in plain steps of <paramref name="step"/> degrees from the placed angle, then halved down to
        /// <see cref="AngleLimitPrecision"/>; not kept. For tests: what <see cref="AngleLimits"/> finds faster.
        /// </summary>
        internal OmsiRoadPieceAngleLimits SearchLimits(double step)
        {
            if (!LaysOut(AngleDegrees, Station))
                return new OmsiRoadPieceAngleLimits(AngleDegrees, AngleDegrees, false);
            return new OmsiRoadPieceAngleLimits(Limit(AngleDegrees, OmsiRoadPieceMouth.MinimumAngle, step, AngleLimitPrecision, angle => LaysOut(angle, Station)),
                Limit(AngleDegrees, OmsiRoadPieceMouth.MaximumAngle, step, AngleLimitPrecision, angle => LaysOut(angle, Station)), true);
        }

        /// <summary>
        /// The stations the mouth can be moved to with <paramref name="angleDegrees"/> (null: the placed angle), from the placed station
        /// outwards (ADR 106, G2): the piece keeps its ends on the main road, so its corners must stay within them, which leaves the mouth the
        /// reserve the insertion gave the piece (<see cref="OmsiRoadPieceInsertion.ReserveMeters"/>; pieces placed before G2 have about 2 m a
        /// side). The limits also end where the object's origin would leave the tile-sized cell it lies in now
        /// (<see cref="OmsiRoadPieceReshapeProblem.TileChange"/>). Found with <see cref="GuidedLimit"/>: a first layout
        /// <see cref="StationLimitSearchStep"/> from the placed station, then the station where the corner on that side reaches the piece's end,
        /// each verified by a layout, down to <see cref="StationLimitPrecision"/>; worked out once per angle and kept, so a front end asks again after the angle
        /// changed and gets the kept limits for an angle it asked before. As with <see cref="AngleLimits"/>, the side road is not looked at,
        /// and the stations that lay out are taken to form one range around the placed station. When the placed station does not lay out
        /// with the angle, both limits are the placed station and <see cref="OmsiRoadPieceStationLimits.PlacedStationLaysOut"/> is false. Null
        /// when the piece cannot be reshaped at all, or the angle is not a number or lies outside 20° to 160°.
        /// </summary>
        public OmsiRoadPieceStationLimits StationLimits(double? angleDegrees = null)
        {
            if (!CanReshape)
                return null;
            var angle = angleDegrees ?? AngleDegrees;
            if (double.IsNaN(angle) || double.IsInfinity(angle) || angle < OmsiRoadPieceMouth.MinimumAngle - 1e-9 || angle > OmsiRoadPieceMouth.MaximumAngle + 1e-9)
                return null;
            if (stationLimits.TryGetValue(angle, out var kept))
                return kept;
            OmsiRoadPieceStationLimits limits;
            var placed = Probe(angle, Station, true);
            if (!placed.Fits)
                limits = new OmsiRoadPieceStationLimits(angle, Station, Station, false);
            else
            {
                LimitProbe At(double station) => Probe(angle, station, true);
                // Towards the piece's start the first corner nears it, towards its end the last corner nears the end.
                limits = new OmsiRoadPieceStationLimits(angle,
                    GuidedLimit(Station, placed, StationLimitPrecision, StationLimitSearchStep, StationLimitPrecision, At, probe => probe.Before),
                    GuidedLimit(Station, placed, Stored.Length - StationLimitPrecision, StationLimitSearchStep, StationLimitPrecision, At, probe => probe.After), true);
            }
            stationLimits[angle] = limits;
            return limits;
        }

        /// <summary>
        /// The station limits with <paramref name="angleDegrees"/> searched in plain steps of <paramref name="step"/> metres from the placed
        /// station, then halved down to <see cref="StationLimitPrecision"/>; not kept. For tests: what <see cref="StationLimits"/> finds faster.
        /// </summary>
        internal OmsiRoadPieceStationLimits SearchStationLimits(double angleDegrees, double step)
        {
            if (!Probe(angleDegrees, Station, true).Fits)
                return new OmsiRoadPieceStationLimits(angleDegrees, Station, Station, false);
            bool Fits(double station) => Probe(angleDegrees, station, true).Fits;
            return new OmsiRoadPieceStationLimits(angleDegrees, Limit(Station, StationLimitPrecision, step, StationLimitPrecision, Fits),
                Limit(Station, Stored.Length - StationLimitPrecision, step, StationLimitPrecision, Fits), true);
        }

        /// <summary>How closely <see cref="StationLimits"/> finds where the layout starts to fail, in metres (a fifth of the handle's 0.5 m step).</summary>
        public const double StationLimitPrecision = 0.1;

        /// <summary>How far from the placed station <see cref="StationLimits"/> lays the piece out first, in metres.</summary>
        public const double StationLimitSearchStep = 2.0;

        /// <summary>How many guesses <see cref="GuidedLimit"/> makes from the room the corners leave before it searches on in plain halvings.</summary>
        private const int GuessRounds = 4;

        /// <summary>A station closer than this to the placed one is the placed one, in metres.</summary>
        public const double StationTolerance = 1e-6;

        private readonly Dictionary<double, OmsiRoadPieceStationLimits> stationLimits = new Dictionary<double, OmsiRoadPieceStationLimits>();

        /// <summary>
        /// The last value that lays out, from <paramref name="placed"/> (which does) towards <paramref name="bound"/>: in steps of
        /// <paramref name="step"/> until one fails, then halved between the last good and the first bad value down to <paramref name="precision"/>.
        /// </summary>
        private static double Limit(double placed, double bound, double step, double precision, Func<double, bool> laysOut)
        {
            var towardsLess = bound < placed;
            var good = placed;
            while (Math.Abs(bound - good) > 1e-9)
            {
                // One step beyond the last good value, at most the bound.
                var next = towardsLess ? Math.Max(bound, good - step) : Math.Min(bound, good + step);
                if (!laysOut(next))
                {
                    // Between the last good value and the first bad one, halved down to the precision.
                    var bad = next;
                    while (Math.Abs(bad - good) > precision + 1e-9)
                    {
                        var middle = (good + bad) / 2.0;
                        if (laysOut(middle))
                            good = middle;
                        else
                            bad = middle;
                    }
                    return good;
                }
                good = next;
            }
            return good;
        }

        private bool LaysOut(double angle, double station)
        {
            var layout = LayOutAt(angle, station, out _, out var invalid, out _);
            return invalid == null && layout.IsBuilt;
        }

        /// <summary>One layout a limit search tried (<see cref="Probe"/>).</summary>
        private struct LimitProbe
        {
            /// <summary>The piece lays out (and, where asked, the object stays in its cell).</summary>
            public bool Fits;

            /// <summary>The piece was laid out, so <see cref="Before"/> and <see cref="After"/> hold.</summary>
            public bool LaidOut;

            /// <summary>The room the mouth leaves before its first corner (to the piece's start) and after its last (to its end), in metres.</summary>
            public double Before;

            public double After;
        }

        /// <summary>
        /// Lays the piece out with <paramref name="angle"/> and <paramref name="station"/> for a limit search: whether it lays out, and the room
        /// its corners leave to the piece's ends. With <paramref name="keepCell"/>, a station whose moved object would leave the cell its origin
        /// lies in now does not fit either (<see cref="MoveObject"/> refuses it with <see cref="OmsiRoadPieceReshapeProblem.TileChange"/>), so the
        /// station limits end at that cell's border: a handle kept within them never reaches a station the plan refuses for the tile.
        /// </summary>
        private LimitProbe Probe(double angle, double station, bool keepCell)
        {
            var layout = LayOutAt(angle, station, out _, out var invalid, out _);
            if (invalid != null || !layout.IsBuilt)
                return new LimitProbe();
            MouthSpan(layout, out var up, out var down);
            var probe = new LimitProbe { Fits = true, LaidOut = true, Before = up, After = layout.Frame.Length - down };
            if (keepCell && Math.Abs(station - Station) > StationTolerance)
            {
                MovedOrigin(layout.Frame, out var east, out var north);
                probe.Fits = InPlacedCell(east, north, out _, out _);
            }
            return probe;
        }

        /// <summary>
        /// The last value that fits, from <paramref name="placed"/> (which does) towards <paramref name="bound"/>, to within
        /// <paramref name="precision"/>: the value returned fits, and one <paramref name="precision"/> further towards the bound does not (or is
        /// past the bound). The layout fails where a corner reaches the piece's end, so the search guesses where the <paramref name="room"/>
        /// runs out: by the line through the room at the placed value and at a first layout <paramref name="firstStep"/> on, then through the
        /// last two layouts, a little short of the point so the guess fits (on a straight road the room changes evenly with the station, and
        /// the first guess is the limit). Each guess is laid out; what fits and what does not then bound the limit, which steps outwards from
        /// the farthest value that fits (doubling, from <paramref name="precision"/> after a guess, from <paramref name="firstStep"/> without
        /// one) until one fails, and is halved down to the precision. A guess that misses (the layout fails for another reason, or the room
        /// does not change evenly) costs only a few layouts more; where the room grows (an angle whose limit has another cause), the doubling
        /// steps and halving find the limit with fewer layouts than plain steps. As
        /// <see cref="Limit"/>, the values that fit are taken to form one range: a value that fits beyond one that does not is not used.
        /// </summary>
        private static double GuidedLimit(double placed, LimitProbe atPlaced, double bound, double firstStep, double precision, Func<double, LimitProbe> probe,
            Func<LimitProbe, double> room)
        {
            if (Math.Abs(bound - placed) <= 1e-9)
                return placed;
            var direction = bound > placed ? 1.0 : -1.0;
            double Clamp(double value) => direction > 0.0 ? Math.Max(placed, Math.Min(bound, value)) : Math.Min(placed, Math.Max(bound, value));
            var fitting = new List<double>();
            double? bad = null;
            double previous = placed, previousRoom = room(atPlaced);
            var next = Clamp(placed + direction * firstStep);
            var guessed = false;
            for (var round = 0; round < GuessRounds; round++)
            {
                var tried = probe(next);
                if (tried.Fits)
                    fitting.Add(next);
                else if (bad == null || direction * (bad.Value - next) > 0.0)
                    bad = next;
                if (!tried.LaidOut)
                    break;
                var nextRoom = room(tried);
                if (Math.Abs(nextRoom - previousRoom) < 1e-9)
                    break;
                // Where the room runs out, by the line through the last two layouts; half the precision short of it, so the guess fits.
                var guess = Clamp(next - nextRoom * (next - previous) / (nextRoom - previousRoom) - direction * precision / 2.0);
                previous = next;
                previousRoom = nextRoom;
                // No guess where the room does not run out ahead (it grows), none back where the value fits, none at or past a value that fails.
                if (Math.Abs(guess - next) < precision / 2.0 || Math.Abs(guess - placed) <= 1e-9 || (tried.Fits && direction * (guess - next) <= 0.0) ||
                    (bad.HasValue && direction * (guess - bad.Value) >= 0.0))
                    break;
                next = guess;
                guessed = true;
            }
            // The farthest value that fits before the nearest one that does not.
            var good = placed;
            foreach (var value in fitting)
                if (direction * (value - good) > 0.0 && (bad == null || direction * (bad.Value - value) > 0.0))
                    good = value;
            // Near a guess on in small steps; without one (the room did not lead anywhere), in steps of the first one, as plain steps would.
            var step = guessed ? precision : firstStep;
            while (bad == null)
            {
                if (Math.Abs(bound - good) <= 1e-9)
                    return good;
                var value = Clamp(good + direction * step);
                if (probe(value).Fits)
                {
                    good = value;
                    step *= 2.0;
                }
                else
                    bad = value;
            }
            while (Math.Abs(bad.Value - good) > precision + 1e-9)
            {
                var middle = (good + bad.Value) / 2.0;
                if (probe(middle).Fits)
                    good = middle;
                else
                    bad = middle;
            }
            return good;
        }

        /// <summary>
        /// The piece laid out with a new angle and station (not built), and the definition it was laid out from in <paramref name="edited"/>. The
        /// arm is as long as the new angle needs when the placed piece leaves it automatic; a fixed length stays when it is at least that,
        /// otherwise it is lengthened to it (<paramref name="lengthenedFrom"/> the fixed length then). Free marking points on the main road's arms
        /// keep their place on the road (<see cref="KeepMainArmPoints"/>). <paramref name="invalid"/> holds the findings of a definition that is
        /// not valid (the layout is null then).
        /// </summary>
        private OmsiRoadPieceLayout LayOutAt(double angle, double station, out OmsiRoadPieceDefinition edited, out string invalid, out double? lengthenedFrom)
        {
            LayoutCount++;
            lengthenedFrom = null;
            edited = OmsiRoadPieceEditing.Copy(Stored);
            var mouth = edited.Mouths[0];
            mouth.AngleDegrees = angle;
            if (Math.Abs(station - Station) > StationTolerance)
            {
                mouth.Station = station;
                KeepMainArmPoints(edited.Markings, station - Station);
            }
            var fixedLength = mouth.ArmLength;
            mouth.ArmLength = null;
            var check = new OmsiRoadPieceEdit { Stored = Stored };
            invalid = OmsiRoadPieceEditing.Validated(check, edited) ? null : check.Problem;
            if (invalid != null)
                return null;
            var layout = OmsiRoadPieceEditing.LayOut(edited, mainSli, sideSli);
            // The placed layout is laid out (once) only when a free point on the side arm needs it.
            if (layout.IsBuilt && Math.Abs(angle - AngleDegrees) > 1e-9 && edited.Markings.Points.Exists(point => point.Arm == 2))
                KeepSideArmPoints(edited.Markings, PlacedLayout(), layout);
            if (!layout.IsBuilt || !fixedLength.HasValue)
                return layout;
            if (fixedLength.Value < layout.Arm.Length - 1e-6)
            {
                mouth.ArmLength = layout.Arm.Length;
                lengthenedFrom = fixedLength.Value;
                return layout;
            }
            mouth.ArmLength = fixedLength;
            return Math.Abs(fixedLength.Value - layout.Arm.Length) > 1e-9 ? OmsiRoadPieceEditing.LayOut(edited, mainSli, sideSli) : layout;
        }

        /// <summary>The port's [splinehelper] as the layout puts it, in the object's frame (as <see cref="OmsiRoadPieceModel.Connections"/> has it).</summary>
        private static OmsiSplineHelper PortHelper(OmsiRoadPieceLayout layout, string profilePath)
        {
            var arm = layout.Arm;
            var heading = Math.Atan2(arm.DirectionX, arm.DirectionY) * 180.0 / Math.PI;
            return new OmsiSplineHelper { SplinePath = profilePath, X = arm.Port.X, Height = arm.Port.H, Y = arm.Port.Y, HeadingDegrees = (heading % 360.0 + 360.0) % 360.0 };
        }

        /// <summary>
        /// The world position (east, north) of a point of the piece's layout (<see cref="OmsiPiecePoint"/>, in the object's frame with its height over
        /// the frame's origin) once the piece stands as <paramref name="piece"/> in <paramref name="tile"/>: turned with the object's bank, pitch and
        /// heading and put at its place. Where the object stands as the layout's frame does (as a placed piece does), this is the point's place in
        /// the tile (<see cref="OmsiRoadPieceFrame.ToTile"/>).
        /// </summary>
        public static OmsiMapPoint PieceToWorld(OmsiPiecePoint point, OmsiTileSummary tile, OmsiObjectRecord piece, double tileSizeMeters)
        {
            return PieceToWorld(point, tile, piece.LocalX, piece.LocalY, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees, tileSizeMeters);
        }

        /// <summary>As the overload above, for an object standing at tile-local <paramref name="localX"/>, <paramref name="localY"/> turned so.</summary>
        internal static OmsiMapPoint PieceToWorld(OmsiPiecePoint point, OmsiTileSummary tile, double localX, double localY, double heading, double pitch, double bank,
            double tileSizeMeters)
        {
            var origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, localX, localY, tileSizeMeters);
            OmsiTerrainHoleCatalog.Rotate(point.X, point.H, point.Y, heading, pitch, bank, out var east, out var north);
            return new OmsiMapPoint(origin.X + east, origin.Y + north);
        }

        private static OmsiJunctionPort Place(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, OmsiSplineHelper helper)
        {
            return Place(summary, tile, piece, piece.LocalX, piece.LocalY, piece.Height, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees, helper);
        }

        /// <summary>A connection point of the piece in world metres, for the object standing in <paramref name="tile"/> as given.</summary>
        private static OmsiJunctionPort Place(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, double localX, double localY, double height,
            double heading, double pitch, double bank, OmsiSplineHelper helper)
        {
            var port = OmsiJunctionCatalog.Place(new[] { helper }, tile, piece, summary.TileSizeMeters, localX, localY, height, heading, pitch, bank)[0];
            port.Index = PortIndex;
            return port;
        }

        /// <summary>
        /// Puts the object where the mouth at its new station has it (ADR 106, G2), as inserting the piece there would place it: at the origin of
        /// <paramref name="moved"/> (the frame of the layout at the new station, on the main carriageway's edge), turned as the main road runs
        /// there, at the road's surface height there. The layout is made on the piece's main road as a section of its own; the placed object
        /// maps that section onto the map (the origin of the frame at the placed station onto the object's place, its heading onto the object's
        /// heading, its height onto the object's height), and the same mapping takes the new origin to the object's new place. Pitch and bank
        /// stay as placed (the insertion places pieces level). The plan gets that place in any case, so a refused preview still draws where the
        /// object would stand (<see cref="OmsiRoadPieceReshapePlan.ToWorld"/>); when the new origin lies in another cell than the placed one
        /// (<see cref="PlacedCell"/>; a piece standing outside its tile may move within the cell it stands in and back into its own tile), the plan is refused
        /// with <see cref="OmsiRoadPieceReshapeProblem.TileChange"/> and <see cref="OmsiRoadPieceReshapePlan.ObjectMoves"/> stays false.
        /// </summary>
        private void MoveObject(OmsiRoadPieceReshapePlan plan, OmsiRoadPieceFrame moved)
        {
            var placed = MovedOrigin(moved, out var east, out var north);
            var size = Summary.TileSizeMeters;
            plan.LocalX = east - Tile.X * size;
            plan.LocalY = north - Tile.Y * size;
            plan.Height = Piece.Height + moved.OriginHeight - placed.OriginHeight;
            var heading = Piece.HeadingDegrees + (moved.OriginHeadingRadians - placed.OriginHeadingRadians) * 180.0 / Math.PI;
            plan.HeadingDegrees = (heading % 360.0 + 360.0) % 360.0;
            if (!InPlacedCell(east, north, out var cellX, out var cellY))
            {
                PlacedCell(out var placedX, out var placedY);
                Fail(plan, OmsiRoadPieceReshapeProblem.TileChange,
                    "Moved there, the origin of road piece " + Int(Piece.Id) + " would lie in tile " + Int(cellX) + " " + Int(cellY) + " instead of " + Int(placedX) +
                    " " + Int(placedY) + "; the piece stays in tile " + Int(Tile.X) + " " + Int(Tile.Y) + ", so its mouth is not moved that far.",
                    Int(cellX) + " " + Int(cellY));
                return;
            }
            plan.ObjectMoves = true;
        }

        /// <summary>
        /// Where the object's origin goes (world east and north) with the mouth at the station of <paramref name="moved"/>, as
        /// <see cref="MoveObject"/> puts it; returns the frame at the placed station on the same section, which maps the layout onto the map.
        /// </summary>
        private OmsiRoadPieceFrame MovedOrigin(OmsiRoadPieceFrame moved, out double east, out double north)
        {
            // The frame at the placed station on the same section: the same function the layout makes its frame with, only the station differs.
            var placed = new OmsiRoadPieceFrame(moved.Spline, moved.StartDistance, moved.Length, Station, moved.OriginT, moved.HalfCantWidth);
            var turn = (Piece.HeadingDegrees - placed.OriginHeadingRadians * 180.0 / Math.PI) * Math.PI / 180.0;
            double dx = moved.OriginTileX - placed.OriginTileX, dy = moved.OriginTileY - placed.OriginTileY;
            var origin = OmsiMapGeometry.TileLocalToWorld(Tile.X, Tile.Y, Piece.LocalX, Piece.LocalY, Summary.TileSizeMeters);
            east = origin.X + dx * Math.Cos(turn) + dy * Math.Sin(turn);
            north = origin.Y - dx * Math.Sin(turn) + dy * Math.Cos(turn);
            return placed;
        }

        /// <summary>
        /// The tile-sized cell the placed object's origin lies in. Normally its own tile; a piece the insertion left standing outside its tile
        /// (the tile its origin lies in is not part of the map, ADR 012) has another one.
        /// </summary>
        private void PlacedCell(out int cellX, out int cellY)
        {
            var size = Summary.TileSizeMeters;
            var origin = OmsiMapGeometry.TileLocalToWorld(Tile.X, Tile.Y, Piece.LocalX, Piece.LocalY, size);
            cellX = (int)Math.Floor(origin.X / size);
            cellY = (int)Math.Floor(origin.Y / size);
        }

        /// <summary>
        /// True when a moved origin (world east and north) lies in the cell the placed one lies in (<see cref="PlacedCell"/>) or in the object's own
        /// tile: only a move into a third cell would change the object's tile (<see cref="OmsiRoadPieceReshapeProblem.TileChange"/>). A piece
        /// standing outside its tile may be moved within the cell it stands in and back into its own tile, which is where it belongs.
        /// </summary>
        private bool InPlacedCell(double east, double north, out int cellX, out int cellY)
        {
            var size = Summary.TileSizeMeters;
            cellX = (int)Math.Floor(east / size);
            cellY = (int)Math.Floor(north / size);
            PlacedCell(out var placedX, out var placedY);
            return cellX == placedX && cellY == placedY || cellX == Tile.X && cellY == Tile.Y;
        }

        /// <summary>
        /// Keeps free marking points on the main road's arms where they are on the road while the mouth moves by <paramref name="shift"/> metres:
        /// they count along from the mouth's station (arm 0 back towards the piece's start, arm 1 on towards its end,
        /// <see cref="OmsiRoadPieceMarkingFrame.Place"/>), so arm 0's grow by the shift and arm 1's shrink by it. Points on the side arm (arm 2)
        /// count from the mouth point along the arm and move with it, as the mouth's own markings do; lines, areas and arrows name anchors and
        /// points by key and follow them. Point entries that could not be read stay as they are.
        /// </summary>
        internal static void KeepMainArmPoints(OmsiMarkingSet markings, double shift)
        {
            foreach (var point in markings.Points)
            {
                if (point.Arm == 0)
                    point.Along += shift;
                else if (point.Arm == 1)
                    point.Along -= shift;
            }
        }

        /// <summary>
        /// Keeps free marking points on the side arm (arm 2) where they lie across the side road and how far they lie off the main road
        /// while the mouth turns (G1): a point counts along the arm's axis from the mouth point and across it, so with the arm turned it would
        /// turn about the mouth point with it, and a cycle crossing or a line laid along the main carriageway's edge would slant by the change
        /// of angle. Each point keeps its across and gets the along at which it lies as far off the main road (t of the main road's frame) in
        /// <paramref name="turned"/> as it did in <paramref name="placed"/>, as the give-way anchors of the side arm do. Nothing changes
        /// without the placed layout or where the arm did not turn.
        /// </summary>
        internal static void KeepSideArmPoints(OmsiMarkingSet markings, OmsiRoadPieceLayout placed, OmsiRoadPieceLayout turned)
        {
            if (placed == null || turned == null || !placed.IsBuilt || !turned.IsBuilt)
                return;
            double oldX = placed.Arm.DirectionX, oldY = placed.Arm.DirectionY, newX = turned.Arm.DirectionX, newY = turned.Arm.DirectionY;
            if (Math.Abs(oldX - newX) < 1e-12 && Math.Abs(oldY - newY) < 1e-12)
                return;
            foreach (var point in markings.Points)
            {
                if (point.Arm != 2)
                    continue;
                var across = point.Across;
                // Right of the direction (dx, dy) in plan is (dy, -dx), as OmsiRoadPieceMarkingFrame.Place has it.
                placed.Frame.ToCurve(point.Along * oldX + across * oldY, point.Along * oldY - across * oldX, out _, out var wanted);
                double Off(double along)
                {
                    turned.Frame.ToCurve(along * newX + across * newY, along * newY - across * newX, out _, out var t);
                    return t - wanted;
                }
                // t changes almost linearly along the arm (by the sine of the angle, at least sin 20°): a few Newton steps.
                var guess = point.Along;
                for (var step = 0; step < 8; step++)
                {
                    var off = Off(guess);
                    if (Math.Abs(off) < 1e-7)
                        break;
                    var slope = Off(guess + 0.5) - off;
                    if (Math.Abs(slope) < 1e-3 || double.IsNaN(slope))
                    {
                        guess = double.NaN;
                        break;
                    }
                    guess -= off * 0.5 / slope;
                }
                if (!double.IsNaN(guess) && !double.IsInfinity(guess))
                    point.Along = guess;
            }
        }

        /// <summary>
        /// Warns of free points on the main road's arms that keep their place while the mouth moves and so come to lie in the new mouth (between
        /// its corners, beyond the main carriageway's edge on the mouth's side), off the piece, or on the kerb or footway where the placed mouth
        /// was (between its corners, beyond the edge on the mouth's side, and not in the moved mouth) (<see cref="OmsiRoadPieceReshapePlan.DisplacedMarkingPoints"/>).
        /// </summary>
        private void CheckMarkingPoints(OmsiRoadPieceReshapePlan plan, OmsiRoadPieceDefinition edited, OmsiRoadPieceLayout layout)
        {
            var frame = layout.Frame;
            var sigma = edited.Mouths[0].Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            MouthSpan(layout, out var up, out var down);
            // The placed mouth, for points that lay in it and now lie on the kerb or footway the moved mouth leaves behind; laid out only when
            // a point on the main road's arms is there to check.
            OmsiRoadPieceLayout old = null;
            double oldUp = 0.0, oldDown = 0.0;
            foreach (var point in edited.Markings.Points)
            {
                if (point.Arm != 0 && point.Arm != 1)
                    continue;
                var s = point.Arm == 0 ? frame.MouthStation - point.Along : frame.MouthStation + point.Along;
                var t = point.Arm == 0 ? -point.Across : point.Across;
                string where = null;
                if (s < -1e-6 || s > frame.Length + 1e-6)
                    where = "off the piece";
                else if (s > up && s < down && sigma * t > sigma * frame.OriginT - 1e-6)
                    where = "in the moved mouth";
                else
                {
                    if (old == null)
                    {
                        old = PlacedLayout();
                        if (old != null)
                            MouthSpan(old, out oldUp, out oldDown);
                    }
                    if (old != null && s > oldUp && s < oldDown && sigma * t > sigma * old.Frame.OriginT - 1e-6)
                        where = "on the kerb or footway where the mouth was";
                }
                if (where == null)
                    continue;
                plan.DisplacedMarkingPoints.Add(point.Key);
                plan.Warnings.Add("Marking point " + point.Key + " keeps its place on the main road and now lies " + where + "; check it.");
            }
        }

        /// <summary>Where the mouth of <paramref name="layout"/> leaves the main carriageway: from its first corner to its last, in metres along the piece.</summary>
        private static void MouthSpan(OmsiRoadPieceLayout layout, out double up, out double down)
        {
            up = down = layout.Frame.MouthStation;
            foreach (var corner in layout.Corners)
                if (corner.Upstream)
                    up = Math.Min(up, corner.MainStation);
                else
                    down = Math.Max(down, corner.MainStation);
        }

        /// <summary>The piece laid out as placed (angle and station), worked out once; null when it does not lay out (such as after its profile changed).</summary>
        private OmsiRoadPieceLayout PlacedLayout()
        {
            if (!placedLayoutTried)
            {
                placedLayoutTried = true;
                var layout = LayOutAt(AngleDegrees, Station, out _, out var invalid, out _);
                placedLayout = invalid == null && layout.IsBuilt ? layout : null;
            }
            return placedLayout;
        }

        private OmsiRoadPieceLayout placedLayout;
        private bool placedLayoutTried;

        /// <summary>
        /// The free spline end nearest to the port within <see cref="OmsiRoadPieceEditing.PortSearchMeters"/> in plan and in height whose road
        /// leaves it into the piece (within 90°), as a joined side road does; null when none is. <paramref name="matches"/> counts every end
        /// that would do. Only splines of the port's tile and the eight around it are looked at: a tile holds the splines that start in it,
        /// so one from farther away would have to be longer than a tile's edge (300 m, 371.9 m) to end at the port.
        /// </summary>
        private static OmsiSplineEnd FindSideEnd(OmsiMapSummary summary, OmsiJunctionPort port, out double offset, out double rise, out double turn, out int matches)
        {
            OmsiSplineEnd best = null;
            offset = rise = turn = 0.0;
            matches = 0;
            var bestDistance = double.MaxValue;
            var size = summary.TileSizeMeters;
            var portTileX = (int)Math.Floor(port.Position.X / size);
            var portTileY = (int)Math.Floor(port.Position.Y / size);
            foreach (var tile in summary.Tiles)
            {
                if (Math.Abs(tile.X - portTileX) > 1 || Math.Abs(tile.Y - portTileY) > 1)
                    continue;
                foreach (var spline in tile.Splines)
                {
                    for (var end = 0; end < 2; end++)
                    {
                        var candidate = new OmsiSplineEnd(tile, spline, end == 1);
                        if (!candidate.IsFree)
                            continue;
                        var position = candidate.Position(size);
                        var distance = Math.Sqrt((position.X - port.Position.X) * (position.X - port.Position.X) + (position.Y - port.Position.Y) * (position.Y - port.Position.Y));
                        if (distance > OmsiRoadPieceEditing.PortSearchMeters)
                            continue;
                        // A road passing above or below the port, on a bridge or in a cutting, is not joined to it.
                        if (Math.Abs(candidate.Height - port.Height) > OmsiRoadPieceEditing.PortSearchMeters)
                            continue;
                        // A road continuing from the end would run into the piece, against the port's outward heading.
                        var off = Math.Abs(OmsiRoadPlanner.Normalize(candidate.OutwardHeadingDegrees - port.OutwardHeadingDegrees - 180.0));
                        if (off > 90.0)
                            continue;
                        matches++;
                        if (distance >= bestDistance)
                            continue;
                        best = candidate;
                        bestDistance = distance;
                        offset = distance;
                        rise = candidate.Height - port.Height;
                        turn = off;
                    }
                }
            }
            return best;
        }

        private static OmsiSplineRecord Copy(OmsiSplineRecord spline)
        {
            return new OmsiSplineRecord
            {
                AssetPath = spline.AssetPath, Id = spline.Id, PreviousId = spline.PreviousId, NextId = spline.NextId, LocalX = spline.LocalX, LocalY = spline.LocalY,
                HeadingDegrees = spline.HeadingDegrees, LengthMeters = spline.LengthMeters, RadiusMeters = spline.RadiusMeters, Height = spline.Height,
                EndHeight = spline.EndHeight
            };
        }

        private void Fail(OmsiRoadPieceReshapeProblem kind, string problem, string detail)
        {
            ProblemKind = kind;
            Problem = problem;
            ProblemDetail = detail ?? string.Empty;
        }

        private static OmsiRoadPieceReshapePlan Fail(OmsiRoadPieceReshapePlan plan, OmsiRoadPieceReshapeProblem kind, string problem, string detail)
        {
            plan.ProblemKind = kind;
            plan.Problem = problem;
            plan.ProblemDetail = detail ?? string.Empty;
            return plan;
        }

        private static OmsiRoadPieceReshapePlan FailLayout(OmsiRoadPieceReshapePlan plan, OmsiRoadPieceLayout layout)
        {
            var findings = string.Join(" ", layout.Errors);
            plan.Layout = layout;
            var where = Math.Abs(plan.StationShiftMeters) > StationTolerance ? " with the mouth at " + Format(plan.Station) + " m" : string.Empty;
            return Fail(plan, OmsiRoadPieceReshapeProblem.CannotLayOut, "The piece cannot be laid out at " + Format(plan.AngleDegrees) + "°" + where + ": " + findings,
                findings);
        }

        private static OmsiRoadPieceReshapeProblem KindOf(OmsiRoadPieceProblem kind)
        {
            switch (kind)
            {
                case OmsiRoadPieceProblem.ReadOnly: return OmsiRoadPieceReshapeProblem.ReadOnly;
                case OmsiRoadPieceProblem.NoMouth: return OmsiRoadPieceReshapeProblem.NoMouth;
                case OmsiRoadPieceProblem.ProfileMissing: return OmsiRoadPieceReshapeProblem.ProfileMissing;
                case OmsiRoadPieceProblem.CannotLayOut: return OmsiRoadPieceReshapeProblem.CannotLayOut;
                case OmsiRoadPieceProblem.None: return OmsiRoadPieceReshapeProblem.None;
                default: return OmsiRoadPieceReshapeProblem.CannotBuild;
            }
        }

        private static string Format(double value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static string Int(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
