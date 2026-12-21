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

        /// <summary>Moving the mouth along the main road is not possible yet (G2); the detail is the station asked for.</summary>
        StationNotSupported,

        /// <summary>The piece cannot be laid out with the change, such as a corner reaching past the piece's end; the detail is the layout's findings (English).</summary>
        CannotLayOut,

        /// <summary>The changed piece was laid out but cannot be built or is not valid; the detail is the finding (English).</summary>
        CannotBuild,

        /// <summary>The side road on the port ends too near the junction to be led to the new port.</summary>
        SideRoadTooShort,

        /// <summary>No piece leads the side road to the new port without a kink; the detail is the road planner's finding (English).</summary>
        SideRoadCannotBeLed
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

        /// <summary>The angle asked for and the mouth's station (unchanged in G1).</summary>
        public double AngleDegrees { get; internal set; }

        public double Station { get; internal set; }

        /// <summary>True for a preview: laid out only, without the piece's meshes, files and paths (<see cref="Model"/> is null); cannot be applied.</summary>
        public bool IsPreview { get; internal set; }

        /// <summary>True when the angle and station are those of the placed piece: nothing to change.</summary>
        public bool IsUnchanged { get; internal set; }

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
    /// Changes the shape of a placed road piece (ADR 106, G1: the angle of its mouth) and leads the side road to the moved port, as the arm
    /// handles of a star junction do (<see cref="OmsiJunctionRebuild"/>): the side road is cut far enough beyond the new port and a short
    /// piece of its profile closes the gap without a kink. The object stays where it stands, as its origin lies at the mouth's station on
    /// the main carriageway's edge (<see cref="OmsiRoadPieceFrame"/>), which the angle does not move. Prepared once (for a drag: when it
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
        /// The piece with a new angle, laid out only: outline, arm, port and the lead of the side road, for a preview while a handle is dragged.
        /// <see cref="OmsiRoadPieceReshapePlan.CanApply"/> stays false; plan with <see cref="Plan"/> to put it in place.
        /// </summary>
        /// <param name="station">The mouth's station from the piece's start; null or the placed one in G1 (moving the mouth comes with G2).</param>
        /// <param name="angleDegrees">The new angle between the main road's direction and the side road, 20° to 160°; null keeps the placed one.</param>
        public OmsiRoadPieceReshapePlan PlanPreview(double? station, double? angleDegrees)
        {
            return Plan(station, angleDegrees, true);
        }

        /// <summary>
        /// The piece with a new angle, built to be put in place with <see cref="OmsiMapSession.ReshapeRoadPiece"/>: as <see cref="PlanPreview"/>,
        /// plus the piece's meshes, files and paths. A placed piece with an automatic arm length keeps it automatic; a fixed one is kept, or
        /// lengthened to what the new angle needs (with a warning).
        /// </summary>
        public OmsiRoadPieceReshapePlan Plan(double? station, double? angleDegrees)
        {
            return Plan(station, angleDegrees, false);
        }

        private OmsiRoadPieceReshapePlan Plan(double? station, double? angleDegrees, bool preview)
        {
            var plan = new OmsiRoadPieceReshapePlan(this) { IsPreview = preview, PortBefore = Port, Station = Station, AngleDegrees = angleDegrees ?? AngleDegrees };
            if (!CanReshape)
                return Fail(plan, ProblemKind, Problem, ProblemDetail);
            plan.Warnings.AddRange(Warnings);
            if (station.HasValue && (double.IsNaN(station.Value) || Math.Abs(station.Value - Station) > 1e-6))
                return Fail(plan, OmsiRoadPieceReshapeProblem.StationNotSupported, "The mouth cannot be moved along the road yet.",
                    station.Value.ToString("0.##", CultureInfo.InvariantCulture));
            var angle = plan.AngleDegrees;
            if (double.IsNaN(angle) || double.IsInfinity(angle) || angle < OmsiRoadPieceMouth.MinimumAngle - 1e-9 || angle > OmsiRoadPieceMouth.MaximumAngle + 1e-9)
                return Fail(plan, OmsiRoadPieceReshapeProblem.AngleOutOfRange,
                    "The mouth's angle must lie between " + Format(OmsiRoadPieceMouth.MinimumAngle) + "° and " + Format(OmsiRoadPieceMouth.MaximumAngle) + "°, not " +
                    Format(angle) + "°.", Format(angle));
            if (Math.Abs(angle - AngleDegrees) < 1e-6)
            {
                plan.IsUnchanged = true;
                plan.Port = Port;
                // A preview back at the placed angle still shows the piece's outline (the layout of the angle it has).
                if (preview)
                {
                    var placedLayout = LayOutAt(AngleDegrees, out _, out var placedInvalid, out _);
                    if (placedInvalid == null && placedLayout.IsBuilt)
                        plan.Layout = placedLayout;
                }
                return plan;
            }

            var layout = LayOutAt(angle, out var edited, out var invalid, out var lengthenedFrom);
            if (invalid != null)
                return Fail(plan, OmsiRoadPieceReshapeProblem.CannotBuild, invalid, invalid);
            if (!layout.IsBuilt)
                return FailLayout(plan, layout);
            var mouth = edited.Mouths[0];
            if (lengthenedFrom.HasValue)
            {
                plan.ArmLengthened = true;
                plan.Warnings.Add("The arm is lengthened from " + Format(lengthenedFrom.Value) + " m to " + Format(layout.Arm.Length) + " m for the new angle.");
            }
            plan.Edited = edited;
            plan.Layout = layout;
            plan.ArmLength = layout.Arm.Length;
            plan.Port = Place(Summary, Tile, Piece, PortHelper(layout, mouth.ProfilePath));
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
        /// (<see cref="OmsiRoadPieceReshapePlan.ProblemKind"/> <see cref="OmsiRoadPieceReshapeProblem.CannotLayOut"/>). Searched in steps of
        /// <see cref="AngleLimitSearchStep"/> from the placed angle until the first angle that fails, then halved down to
        /// <see cref="AngleLimitPrecision"/> between; worked out once and kept. The side road is not looked at: whether it can be led to the
        /// port is up to each plan. Null when the piece cannot be reshaped at all.
        /// <para>
        /// The angles that lay out are taken to form one range around the placed angle. A gap narrower than the search step (an angle in
        /// between that does not lay out) is not seen here; the plan for such an angle finds it and is refused with
        /// <see cref="OmsiRoadPieceReshapeProblem.CannotLayOut"/>. When the placed angle itself does not lay out, both limits are the placed
        /// angle and <see cref="OmsiRoadPieceAngleLimits.PlacedAngleLaysOut"/> is false.
        /// </para>
        /// </summary>
        public OmsiRoadPieceAngleLimits AngleLimits()
        {
            if (!CanReshape)
                return null;
            if (angleLimits != null)
                return angleLimits;
            angleLimits = SearchLimits(AngleLimitSearchStep);
            return angleLimits;
        }

        /// <summary>How closely <see cref="AngleLimits"/> finds where the layout starts to fail, in degrees.</summary>
        public const double AngleLimitPrecision = 0.1;

        /// <summary>The step in degrees <see cref="AngleLimits"/> searches outwards with before it halves down to <see cref="AngleLimitPrecision"/>.</summary>
        public const double AngleLimitSearchStep = 5.0;

        private OmsiRoadPieceAngleLimits angleLimits;

        /// <summary>How many layouts this preparation made so far (for tests of how much the limits cost).</summary>
        internal int LayoutCount { get; private set; }

        /// <summary>The limits searched with a step of <paramref name="step"/> degrees, not kept (<see cref="AngleLimits"/> keeps those of its own step).</summary>
        internal OmsiRoadPieceAngleLimits SearchLimits(double step)
        {
            if (!LaysOut(AngleDegrees))
                return new OmsiRoadPieceAngleLimits(AngleDegrees, AngleDegrees, false);
            return new OmsiRoadPieceAngleLimits(Limit(-1.0, step), Limit(1.0, step), true);
        }

        /// <summary>
        /// The last angle that lays out, from the placed angle (which does) towards <paramref name="direction"/> (−1 more acute, +1 more obtuse):
        /// in steps of <paramref name="step"/> until one fails, then halved between the last good and the first bad angle.
        /// </summary>
        private double Limit(double direction, double step)
        {
            var bound = direction < 0.0 ? OmsiRoadPieceMouth.MinimumAngle : OmsiRoadPieceMouth.MaximumAngle;
            var good = AngleDegrees;
            while (Math.Abs(bound - good) > 1e-9)
            {
                // One step beyond the last good angle, at most the bound.
                var next = direction < 0.0 ? Math.Max(bound, good - step) : Math.Min(bound, good + step);
                if (!LaysOut(next))
                {
                    // Between the last good angle and the first bad one, halved down to the precision.
                    var bad = next;
                    while (Math.Abs(bad - good) > AngleLimitPrecision + 1e-9)
                    {
                        var middle = (good + bad) / 2.0;
                        if (LaysOut(middle))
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

        private bool LaysOut(double angle)
        {
            var layout = LayOutAt(angle, out _, out var invalid, out _);
            return invalid == null && layout.IsBuilt;
        }

        /// <summary>
        /// The piece laid out with a new angle (not built), and the definition it was laid out from in <paramref name="edited"/>. The arm is as
        /// long as the new angle needs when the placed piece leaves it automatic; a fixed length stays when it is at least that, otherwise it
        /// is lengthened to it (<paramref name="lengthenedFrom"/> the fixed length then). <paramref name="invalid"/> holds the findings of a
        /// definition that is not valid (the layout is null then).
        /// </summary>
        private OmsiRoadPieceLayout LayOutAt(double angle, out OmsiRoadPieceDefinition edited, out string invalid, out double? lengthenedFrom)
        {
            LayoutCount++;
            lengthenedFrom = null;
            edited = OmsiRoadPieceEditing.Copy(Stored);
            var mouth = edited.Mouths[0];
            mouth.AngleDegrees = angle;
            var fixedLength = mouth.ArmLength;
            mouth.ArmLength = null;
            var check = new OmsiRoadPieceEdit { Stored = Stored };
            invalid = OmsiRoadPieceEditing.Validated(check, edited) ? null : check.Problem;
            if (invalid != null)
                return null;
            var layout = OmsiRoadPieceEditing.LayOut(edited, mainSli, sideSli);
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
            var origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, piece.LocalX, piece.LocalY, tileSizeMeters);
            OmsiTerrainHoleCatalog.Rotate(point.X, point.H, point.Y, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees, out var east, out var north);
            return new OmsiMapPoint(origin.X + east, origin.Y + north);
        }

        private static OmsiJunctionPort Place(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, OmsiSplineHelper helper)
        {
            var port = OmsiJunctionCatalog.Place(new[] { helper }, tile, piece, summary.TileSizeMeters, piece.LocalX, piece.LocalY, piece.Height, piece.HeadingDegrees,
                piece.PitchDegrees, piece.BankDegrees)[0];
            port.Index = PortIndex;
            return port;
        }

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
            return Fail(plan, OmsiRoadPieceReshapeProblem.CannotLayOut, "The piece cannot be laid out at " + Format(plan.AngleDegrees) + "°: " + findings, findings);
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
