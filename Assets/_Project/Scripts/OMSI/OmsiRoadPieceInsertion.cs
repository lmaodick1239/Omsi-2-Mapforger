using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// How a road piece with one mouth (ADR 106, M1 step 7) would sit in a road: the part of the main spline it replaces, its definition and
    /// built model, the object's place, the port the side road starts at and the height check. <see cref="Problem"/> says why it cannot go there.
    /// </summary>
    public sealed class OmsiRoadPieceInsertionPlan
    {
        /// <summary>The main spline's tile and the spline as it was planned on (kept, so the piece can be made again from it).</summary>
        public OmsiTileSummary Tile { get; internal set; }

        /// <summary>
        /// The main road the piece is planned on: the clicked spline, or, when the piece reaches across joints (ADR 106, M1.8b), one spline
        /// standing for the seamless run of <see cref="Segments"/>, starting where the first of them starts, with the first one's ID. It is never
        /// written; it draws the run as the map does, so a preview can follow it from <see cref="CutStart"/> to <see cref="CutEnd"/>.
        /// </summary>
        public OmsiSplineRecord Spline { get; internal set; }

        /// <summary>Copies of the map's splines <see cref="Spline"/> is made of, in the road's direction; one when the piece lies in one spline.</summary>
        public IReadOnlyList<OmsiSplineRecord> Segments { get; internal set; } = new OmsiSplineRecord[0];

        /// <summary>True when the piece reaches across a joint of two splines of the road.</summary>
        public bool SpansJoints => Segments.Count > 1;

        /// <summary>Where the side road meets the main road's centre line, in metres along <see cref="Spline"/>.</summary>
        public double MouthDistance { get; internal set; }

        /// <summary>Where the main road is cut before and after the piece, in metres along <see cref="Spline"/>; the piece fills exactly this part.</summary>
        public double CutStart { get; internal set; }

        public double CutEnd { get; internal set; }

        public OmsiRoadPieceDefinition Definition { get; internal set; }
        public OmsiRoadPieceModel Model { get; internal set; }

        /// <summary>The tile the object goes into (the one its origin lies in), its tile-local place, absolute height and heading.</summary>
        public OmsiTileSummary ObjectTile { get; internal set; }

        public double LocalX { get; internal set; }
        public double LocalY { get; internal set; }
        public double Height { get; internal set; }
        public double HeadingDegrees { get; internal set; }

        /// <summary>The port of the mouth in world metres: where the side road starts, leaving with this heading, height and gradient.</summary>
        public OmsiMapPoint PortPosition { get; internal set; }

        public double PortHeadingDegrees { get; internal set; }
        public double PortHeight { get; internal set; }
        public double PortGradientPercent { get; internal set; }

        public string SideProfilePath { get; internal set; }

        /// <summary>The new road's height at the mouth less the main road's surface at the mouth's edge.</summary>
        public double HeightDifference { get; internal set; }

        public OmsiJunctionHeightVerdict HeightVerdict { get; internal set; }

        /// <summary>Things to tell, such as the height difference warning or a mouth angle that had to be kept within limits.</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Why the piece cannot be inserted, or null.</summary>
        public string Problem { get; internal set; }

        /// <summary>
        /// True when the piece does not fit into the road here: neither into the one spline nor into the splines that run on seamlessly from it
        /// (same profile, no change of curve, height, gradient or cant at the joints). Longer pieces of the main road would let it.
        /// </summary>
        public bool SplineTooShort { get; internal set; }

        public bool CanInsert => Problem == null && Model != null && Model.IsBuilt;
    }

    /// <summary>
    /// Plans a road piece with one mouth where a new road ends on an existing one (ADR 106, M1 step 7): the mouth on the side and at the
    /// angle the new road comes from, the corners as the layout makes them, the piece reaching up to 8 m past either corner where the road
    /// has room (<see cref="ReserveMeters"/>, at least 2 m; more when the layout needs it) and the height check for T junctions. The piece lies within one spline of the main road or, when that is too short, reaches
    /// across joints into the splines that run on seamlessly from it (M1.8b, <see cref="SeamlessRun"/>). Nothing is written here.
    /// </summary>
    public static class OmsiRoadPieceInsertion
    {
        /// <summary>
        /// The piece reaches at least this far past the corners along the main road: where the road has no room for more
        /// (<see cref="ReserveMeters"/>), and in the margins tried when a piece does not build.
        /// </summary>
        public const double CornerMarginMeters = 2.0;

        /// <summary>
        /// The piece reaches up to this far past the corners on either side where the road has room for it (ADR 106, G2, owner's decision 1b
        /// of 21 December 2026), so the mouth can be moved along the piece afterwards and its angle changed further, both within the piece's
        /// length. Pieces placed before keep their length.
        /// </summary>
        public const double ReserveMeters = 8.0;

        /// <summary>How far around the mouth the main spline is laid out first, to find where the corners reach.</summary>
        private const double SurveyReachMeters = 80.0;

        private static readonly double[] Margins = { CornerMarginMeters, 6.0, 12.0, 24.0 };

        /// <summary>The longest piece the road tool splits a new road into while "Junction piece" is off (<see cref="OmsiRoadRequest.MaximumPieceLength"/>).</summary>
        public const double StandardRoadPieceLengthMeters = 25.0;

        /// <summary>
        /// The longest piece the road tool splits a new road into while "Junction piece" is on (ADR 106, M1.8b). A T piece needs about 35 m of
        /// road (corners plus 2 m on either side, more on sharp angles or wide side roads; with the reserve of up to 8 m a side, which it takes
        /// only where its spline has room, about 47 m); with 60 m most mouths fall inside one spline, and
        /// where they do not, the piece reaches across the joint into the next spline, which a road built in one go joins seamlessly. Longer
        /// splines would follow the terrain more coarsely in the terrain height modes.
        /// </summary>
        public const double JunctionPieceRoadLengthMeters = 60.0;

        /// <summary>The road tool's default piece length for new roads, by the "Junction piece" switch.</summary>
        public static double DefaultRoadPieceLength(bool junctionPieces)
        {
            return junctionPieces ? JunctionPieceRoadLengthMeters : StandardRoadPieceLengthMeters;
        }

        /// <summary>Splines of a run must meet within these limits to count as one road (position, heading, height and cant).</summary>
        private const double SeamMeters = 0.02;

        private const double SeamDegrees = 0.1;
        private const double SeamCantPercent = 0.05;

        /// <summary>How far past the corners a run is followed at most: the survey reach plus the largest margin and some slack.</summary>
        private const double RunReachMeters = SurveyReachMeters + 24.0 + 10.0;

        /// <param name="mouthDistance">Where the new road meets the main spline's centre line, in metres along it.</param>
        /// <param name="towardsX">A world point the side road leaves towards, such as its other end; it sets the mouth's side and angle.</param>
        /// <param name="towardsY">See <paramref name="towardsX"/>.</param>
        /// <param name="sideRoadHeight">The new road's height where it meets the main road, as planned, for the height check.</param>
        /// <param name="readFile">Reads a file by its path relative to the installation (profiles, textures); null when it is missing.</param>
        /// <param name="connections">Turns to make (<see cref="OmsiRoadPiecePaths.Build"/>); null makes all of them.</param>
        public static OmsiRoadPieceInsertionPlan Plan(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline, double mouthDistance,
            double towardsX, double towardsY, double sideRoadHeight, string sideProfilePath, Func<string, byte[]> readFile, string friendlyName = null,
            ICollection<string> connections = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));
            if (readFile == null)
                throw new ArgumentNullException(nameof(readFile));
            if (string.IsNullOrWhiteSpace(sideProfilePath))
                throw new ArgumentException("The side road's profile (.sli) is required.", nameof(sideProfilePath));

            if (double.IsNaN(mouthDistance) || mouthDistance <= 0.0 || mouthDistance >= spline.LengthMeters)
            {
                return new OmsiRoadPieceInsertionPlan
                {
                    Tile = tile, Spline = Copy(spline), Segments = new[] { Copy(spline) }, MouthDistance = mouthDistance, SideProfilePath = sideProfilePath,
                    Problem = "The new road does not meet spline " + Int(spline.Id) + " between its ends."
                };
            }

            // First within the clicked spline alone, as before; only when it is too short does the piece reach across joints.
            // The run is followed only then, as the preview plans often.
            List<OmsiSplineChain.Segment> run = null;
            string stopBefore = null, stopAfter = null;
            string StopReason(bool atStart)
            {
                if (run == null)
                    run = SeamlessRun(summary, tile, spline, out stopBefore, out stopAfter);
                return atStart ? stopBefore : stopAfter;
            }
            var single = PlanOn(summary, tile, spline, new[] { Copy(spline) }, new double[0], mouthDistance, towardsX, towardsY, sideRoadHeight, sideProfilePath,
                readFile, friendlyName, connections, StopReason);
            if (!single.SplineTooShort)
                return single;
            StopReason(true);
            if (run.Count < 2)
                return single;

            var first = run[0];
            var merged = Merge(run);
            var copies = new List<OmsiSplineRecord>();
            var joints = new List<double>();
            foreach (var segment in run)
            {
                copies.Add(Copy(segment.Spline));
                if (!ReferenceEquals(segment, first))
                    joints.Add(segment.Start - first.Start);
            }
            return PlanOn(summary, first.Tile, merged, copies, joints, mouthDistance - first.Start, towardsX, towardsY, sideRoadHeight, sideProfilePath, readFile,
                friendlyName, connections, StopReason);
        }

        /// <summary>
        /// Plans the piece on one spline, the clicked one or the one standing for a seamless run (<see cref="Merge"/>); cuts closer than
        /// <see cref="OmsiRoadPlanner.MinimumLength"/> to an end or to a joint of the run fall on it, as the cut makes no sliver there.
        /// </summary>
        /// <param name="joints">Where the splines of the run meet, in metres along <paramref name="spline"/>.</param>
        /// <param name="stopReason">Why the road does not run on seamlessly before its start (true) or after its end (false).</param>
        private static OmsiRoadPieceInsertionPlan PlanOn(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline, IReadOnlyList<OmsiSplineRecord> segments,
            IReadOnlyList<double> joints, double mouthDistance, double towardsX, double towardsY, double sideRoadHeight, string sideProfilePath,
            Func<string, byte[]> readFile, string friendlyName, ICollection<string> connections, Func<bool, string> stopReason)
        {
            var plan = new OmsiRoadPieceInsertionPlan
            {
                Tile = tile, Spline = Copy(spline), Segments = segments, MouthDistance = mouthDistance, SideProfilePath = sideProfilePath
            };
            var length = spline.LengthMeters;
            var mainSli = readFile(spline.AssetPath);
            var sideSli = readFile(sideProfilePath);
            if (mainSli == null || sideSli == null)
            {
                plan.Problem = "The profile " + (mainSli == null ? spline.AssetPath : sideProfilePath) + " was not found in the installation.";
                return plan;
            }

            // Side and angle from the way the new road leaves the mouth point.
            OmsiMapGeometry.GetLocalFrameAt(spline, mouthDistance, out var centre, out var headingRadians);
            var size = summary.TileSizeMeters;
            var mouthWorld = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, centre.X, centre.Y, size);
            var bearing = Math.Atan2(towardsX - mouthWorld.X, towardsY - mouthWorld.Y) * 180.0 / Math.PI;
            var relative = OmsiRoadPlanner.Normalize(bearing - headingRadians * 180.0 / Math.PI);
            var side = relative >= 0.0 ? OmsiRoadPieceSide.Right : OmsiRoadPieceSide.Left;
            var angle = Math.Abs(relative);
            if (angle < OmsiRoadPieceMouth.MinimumAngle || angle > OmsiRoadPieceMouth.MaximumAngle)
            {
                var kept = Math.Max(OmsiRoadPieceMouth.MinimumAngle, Math.Min(OmsiRoadPieceMouth.MaximumAngle, angle));
                plan.Warnings.Add("The new road meets the main road at " + Degrees(angle) + "; the mouth is built at " + Degrees(kept) + ".");
                angle = kept;
            }

            // First a long piece, to see where the corners leave the main carriageway; then the piece from just before to just after them.
            var surveyStart = Math.Max(0.0, mouthDistance - SurveyReachMeters);
            var surveyEnd = Math.Min(length, mouthDistance + SurveyReachMeters);
            var survey = OmsiRoadPieceGenerator.Build(Definition(spline, surveyStart, surveyEnd, mouthDistance, side, angle, sideProfilePath), mainSli, sideSli,
                Copy(spline));
            if (survey.Layout == null || !survey.Layout.IsBuilt || survey.Layout.Corners.Count == 0)
            {
                plan.Problem = "The mouth cannot be laid out here: " + string.Join(" ", survey.Errors);
                // Where the spline's end kept the survey short, a corner may simply reach past it: more road would let the mouth fit.
                var roomBefore = mouthDistance - surveyStart;
                var roomAfter = surveyEnd - mouthDistance;
                if (roomBefore < SurveyReachMeters - 1e-9 || roomAfter < SurveyReachMeters - 1e-9)
                {
                    plan.SplineTooShort = true;
                    var reason = stopReason?.Invoke(roomBefore < roomAfter);
                    if (reason != null)
                        plan.Problem += " The piece cannot reach further: " + reason + ".";
                }
                return plan;
            }
            var first = double.MaxValue;
            var last = double.MinValue;
            foreach (var corner in survey.Layout.Corners)
            {
                first = Math.Min(first, surveyStart + corner.MainStation);
                last = Math.Max(last, surveyStart + corner.MainStation);
            }

            OmsiRoadPieceModel model = null;
            double cutStart = 0.0, cutEnd = 0.0;
            var errors = new List<string>();
            // First with the reserve on either side (ADR 106, G2), then, should that piece not build, as before: the same margin on both
            // sides, growing. So a piece is inserted wherever it was before the reserve came.
            var attempts = new List<double[]>();
            if (Reserve(first, last, length, joints, out var reserveBefore, out var reserveAfter))
                attempts.Add(new[] { reserveBefore, reserveAfter });
            foreach (var margin in Margins)
                attempts.Add(new[] { margin, margin });
            foreach (var attempt in attempts)
            {
                cutStart = first - attempt[0];
                cutEnd = last + attempt[1];
                if (cutStart < -1e-9 || cutEnd > length + 1e-9)
                {
                    plan.SplineTooShort = true;
                    var where = segments.Count > 1
                        ? "The road is too short here: the junction needs it from " + Metres(cutStart) + " to " + Metres(cutEnd) + " along splines " +
                          Int(segments[0].Id) + " to " + Int(segments[segments.Count - 1].Id) + ", which run on seamlessly for " + Metres(length) + "."
                        : "Spline " + Int(spline.Id) + " is too short here: the junction needs the road from " + Metres(cutStart) + " to " + Metres(cutEnd) +
                          " along it, and it is " + Metres(length) + " long.";
                    var reason = stopReason?.Invoke(cutStart < -1e-9);
                    plan.Problem = where + (reason != null ? " The piece cannot reach further: " + reason + "." : string.Empty);
                    return plan;
                }
                // A cut this close to an end of the spline, or to a joint of a run, falls on it, as cutting the road there would leave a sliver.
                if (cutStart < OmsiRoadPlanner.MinimumLength)
                    cutStart = 0.0;
                if (cutEnd > length - OmsiRoadPlanner.MinimumLength)
                    cutEnd = length;
                foreach (var joint in joints)
                {
                    if (Math.Abs(cutStart - joint) < OmsiRoadPlanner.MinimumLength)
                        cutStart = joint;
                    if (Math.Abs(cutEnd - joint) < OmsiRoadPlanner.MinimumLength)
                        cutEnd = joint;
                }
                var definition = Definition(spline, cutStart, cutEnd, mouthDistance, side, angle, sideProfilePath);
                model = OmsiRoadPieceGenerator.Build(definition, mainSli, sideSli, Copy(spline), null, friendlyName, connections, readFile);
                if (model.IsBuilt)
                    break;
                errors = model.Errors;
            }
            if (model == null || !model.IsBuilt)
            {
                plan.Problem = "The road piece cannot be built here: " + string.Join(" ", errors);
                return plan;
            }
            plan.CutStart = cutStart;
            plan.CutEnd = cutEnd;
            plan.Model = model;
            plan.Definition = model.Definition;
            plan.Warnings.AddRange(model.Warnings);

            // The object stands on its origin, the main carriageway's edge at the mouth, in the tile that origin lies in.
            var frame = model.Layout.Frame;
            var origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, frame.OriginTileX, frame.OriginTileY, size);
            var target = summary.Tiles.Find(candidate => candidate.IsAvailable && candidate.X == (int)Math.Floor(origin.X / size) &&
                                                         candidate.Y == (int)Math.Floor(origin.Y / size)) ?? tile;
            plan.ObjectTile = target;
            plan.LocalX = origin.X - target.X * size;
            plan.LocalY = origin.Y - target.Y * size;
            plan.Height = frame.OriginHeight;
            plan.HeadingDegrees = frame.OriginHeadingRadians * 180.0 / Math.PI;

            var arm = model.Layout.Arm;
            plan.PortPosition = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, arm.PortTileX, arm.PortTileY, size);
            plan.PortHeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI;
            plan.PortHeight = arm.PortHeight;
            plan.PortGradientPercent = arm.PortGradientPercent;

            // The height check for a T junction: the new road against the main road's surface at the mouth's edge.
            plan.HeightDifference = sideRoadHeight - frame.OriginHeight;
            plan.HeightVerdict = OmsiRoadJunctions.HeightVerdictOf(plan.HeightDifference);
            var apart = Metres(Math.Abs(plan.HeightDifference));
            if (plan.HeightVerdict == OmsiJunctionHeightVerdict.PassesOverOrUnder)
                plan.Problem = "The new road passes " + (plan.HeightDifference > 0 ? "over" : "under") + " road " + Int(spline.Id) + " (" + apart +
                               " apart in height): from " + Metres(OmsiRoadJunctions.NoJunctionHeightMeters) + " on there is no junction.";
            else if (plan.HeightVerdict == OmsiJunctionHeightVerdict.JoinsWithWarning)
                plan.Warnings.Add("Height difference " + apart + ": the side road is led onto the main road.");
            return plan;
        }

        /// <summary>
        /// The reserve past the corners on either side (ADR 106, G2): up to <see cref="ReserveMeters"/> each, so the mouth can be moved along
        /// the piece later, but only as far as the road has room. The piece with the reserve reaches into no spline that the piece with
        /// <see cref="CornerMarginMeters"/> does not reach into: the room ends at the first joint (or end of the road) beyond that piece's
        /// cut, so a longer piece never cuts a spline more, and nothing that names another spline can stop it. Each side on its own; at least
        /// <see cref="CornerMarginMeters"/>. False when the reserve is no more than that margin on both sides, or the road is too short for
        /// even the margin (the margins decide then, as before).
        /// </summary>
        /// <param name="first">Where the first corner leaves the main carriageway, in metres along the spline.</param>
        /// <param name="last">Where the last corner leaves it.</param>
        private static bool Reserve(double first, double last, double length, IReadOnlyList<double> joints, out double before, out double after)
        {
            before = after = CornerMarginMeters;
            var start = first - CornerMarginMeters;
            var end = last + CornerMarginMeters;
            if (start < -1e-9 || end > length + 1e-9)
                return false;
            // The cuts of the piece with the margin, as the margins place them, cuts near an end or joint falling on it.
            if (start < OmsiRoadPlanner.MinimumLength)
                start = 0.0;
            if (end > length - OmsiRoadPlanner.MinimumLength)
                end = length;
            foreach (var joint in joints)
            {
                if (Math.Abs(start - joint) < OmsiRoadPlanner.MinimumLength)
                    start = joint;
                if (Math.Abs(end - joint) < OmsiRoadPlanner.MinimumLength)
                    end = joint;
            }
            // The room: back to the start of the spline that cut lies in, on to the end of the one the other cut lies in.
            var roomStart = 0.0;
            var roomEnd = length;
            foreach (var joint in joints)
            {
                if (joint <= start + 1e-9)
                    roomStart = Math.Max(roomStart, joint);
                if (joint >= end - 1e-9)
                    roomEnd = Math.Min(roomEnd, joint);
            }
            before = Math.Max(CornerMarginMeters, Math.Min(ReserveMeters, first - roomStart));
            after = Math.Max(CornerMarginMeters, Math.Min(ReserveMeters, roomEnd - last));
            return before > CornerMarginMeters + 1e-9 || after > CornerMarginMeters + 1e-9;
        }

        /// <summary>A piece's definition for the part of a spline from <paramref name="from"/> to <paramref name="to"/>, as the spline draws it there.</summary>
        internal static OmsiRoadPieceDefinition Definition(OmsiSplineRecord spline, double from, double to, double mouthDistance, OmsiRoadPieceSide side,
            double angle, string sideProfilePath)
        {
            var section = OmsiRoadPieceGenerator.Section(spline, from, to);
            var definition = new OmsiRoadPieceDefinition
            {
                ProfilePath = spline.AssetPath, SplineId = spline.Id, StartStation = from, EndStation = to, Mirrored = spline.IsMirrored,
                Radius = spline.RadiusMeters, StartHeight = section.Height, EndHeight = section.EndHeight, StartGradient = section.GradientStartPercent,
                EndGradient = section.GradientEndPercent, StartCant = section.CantStartPercent, EndCant = section.CantEndPercent,
                StartSkew = section.SkewStart ?? 0.0, EndSkew = section.SkewEnd ?? 0.0, ChainOffset = section.ChainOffset ?? 0.0
            };
            definition.Mouths.Add(new OmsiRoadPieceMouth
            {
                Station = mouthDistance - from, Side = side, AngleDegrees = angle, ProfilePath = sideProfilePath, Mirrored = false
            });
            return definition;
        }

        /// <summary>
        /// The splines around <paramref name="spline"/> that run on from it as one road (ADR 106, M1.8b), in the road's direction, at most
        /// <see cref="RunReachMeters"/> either way: joined by neighbour IDs in the same direction, with the same profile and mirror, the same
        /// curve, and position, heading, height, gradient and cant running on across each joint as one spline would draw them
        /// (<see cref="Merge"/>), with no skew at the joint. Starts are measured from the clicked spline's start. The reasons say why the run
        /// stops before and after; null where it stops only because the reach is enough.
        /// </summary>
        internal static List<OmsiSplineChain.Segment> SeamlessRun(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline, out string stopBefore,
            out string stopAfter)
        {
            var chain = OmsiSplineChain.Around(summary, tile, spline, RunReachMeters);
            var size = summary.TileSizeMeters;
            var clicked = chain.Segments.FindIndex(segment => ReferenceEquals(segment.Spline, spline));
            var run = new List<OmsiSplineChain.Segment> { chain.Segments[clicked] };
            stopAfter = "the road ends after spline " + Int(spline.Id);
            for (var index = clicked + 1; index < chain.Segments.Count; index++)
            {
                if (run[run.Count - 1].End > spline.LengthMeters + RunReachMeters)
                {
                    stopAfter = null;
                    break;
                }
                var next = chain.Segments[index];
                var trial = new List<OmsiSplineChain.Segment>(run) { next };
                var problem = Joins(run[run.Count - 1], next) ?? Seam(trial, size);
                if (problem != null)
                {
                    stopAfter = problem;
                    break;
                }
                run.Add(next);
                stopAfter = "the road ends after spline " + Int(next.Spline.Id);
            }
            if (chain.Segments.Count == clicked + 1 && spline.NextId != 0)
                stopAfter = "spline " + Int(spline.NextId) + " after it does not meet its end";

            stopBefore = "the road ends before spline " + Int(spline.Id);
            for (var index = clicked - 1; index >= 0; index--)
            {
                if (run[0].Start < -RunReachMeters)
                {
                    stopBefore = null;
                    break;
                }
                var previous = chain.Segments[index];
                var trial = new List<OmsiSplineChain.Segment>(run);
                trial.Insert(0, previous);
                var problem = Joins(run[0], previous) ?? Seam(trial, size);
                if (problem != null)
                {
                    stopBefore = problem;
                    break;
                }
                run.Insert(0, previous);
                stopBefore = "the road ends before spline " + Int(previous.Spline.Id);
            }
            if (clicked == 0 && spline.PreviousId != 0)
                stopBefore = "spline " + Int(spline.PreviousId) + " before it does not meet its start";
            return run;
        }

        /// <summary>Why <paramref name="other"/> does not carry on <paramref name="known"/>'s road as the same kind of spline, or null.</summary>
        private static string Joins(OmsiSplineChain.Segment known, OmsiSplineChain.Segment other)
        {
            var id = Int(other.Spline.Id);
            if (other.Reversed)
                return "spline " + id + " runs the other way";
            if (!string.Equals(OmsiRelativePath.Normalize(other.Spline.AssetPath ?? string.Empty), OmsiRelativePath.Normalize(known.Spline.AssetPath ?? string.Empty),
                    StringComparison.OrdinalIgnoreCase))
                return "spline " + id + " has another profile (" + other.Spline.AssetPath + " instead of " + known.Spline.AssetPath + ")";
            if (other.Spline.IsMirrored != known.Spline.IsMirrored)
                return "spline " + id + " is mirrored and spline " + Int(known.Spline.Id) + " is not, or the other way round";
            if (Math.Abs(Curvature(other.Spline) - Curvature(known.Spline)) > 1e-5)
                return "the road changes its curve at spline " + id + " (radius " + Metres(other.Spline.RadiusMeters) + " instead of " +
                       Metres(known.Spline.RadiusMeters) + ")";
            return null;
        }

        private static double Curvature(OmsiSplineRecord spline)
        {
            return Math.Abs(spline.RadiusMeters) <= 0.001 ? 0.0 : 1.0 / spline.RadiusMeters;
        }

        /// <summary>
        /// Why one spline (<see cref="Merge"/>) does not draw the run as its splines do, or null: compared every metre and at each joint for
        /// position, heading, height and cant; skew at an inner joint also breaks it, as the piece has none there.
        /// </summary>
        private static string Seam(List<OmsiSplineChain.Segment> run, double size)
        {
            var first = run[0];
            var merged = Merge(run);
            for (var index = 0; index < run.Count; index++)
            {
                var segment = run[index];
                var spline = segment.Spline;
                var id = Int(spline.Id);
                if (index > 0 && (Math.Abs(spline.SkewStart ?? 0.0) > 1e-6 || Math.Abs(run[index - 1].Spline.SkewEnd ?? 0.0) > 1e-6))
                    return "the road is skewed where spline " + id + " joins";
                var length = spline.LengthMeters;
                for (var along = 0.0; ; along = Math.Min(length, along + 1.0))
                {
                    var distance = segment.Start - first.Start + along;
                    OmsiMapGeometry.GetLocalFrameAt(merged, distance, out var one, out var oneHeading);
                    OmsiMapGeometry.GetLocalFrameAt(spline, along, out var own, out var ownHeading);
                    var a = OmsiMapGeometry.TileLocalToWorld(first.Tile.X, first.Tile.Y, one.X, one.Y, size);
                    var b = OmsiMapGeometry.TileLocalToWorld(segment.Tile.X, segment.Tile.Y, own.X, own.Y, size);
                    var gap = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
                    if (gap > SeamMeters)
                        return "spline " + id + " does not join seamlessly (" + Metres(gap) + " apart)";
                    if (Math.Abs(OmsiRoadPlanner.Normalize((oneHeading - ownHeading) * 180.0 / Math.PI)) > SeamDegrees)
                        return "spline " + id + " does not join seamlessly (it turns at the joint)";
                    var height = Math.Abs(merged.HeightAt(distance) - spline.HeightAt(along));
                    if (height > SeamMeters)
                        return "the height of spline " + id + " does not run on from the road before it (" + Metres(height) + " off)";
                    if (Math.Abs(merged.CantAtPercent(distance) - spline.CantAtPercent(along)) > SeamCantPercent)
                        return "the cant of spline " + id + " does not run on from the road before it";
                    if (along >= length)
                        break;
                }
            }
            return null;
        }

        /// <summary>
        /// One spline for a run of splines that continue each other: the first one's record (profile, mirror, ID, place in its tile) over the
        /// whole length, the curve unchanged, its gradient changing evenly from the first spline's start to the last one's end, its cant from the
        /// first one's start to the last one's end. Only for planning and drawing; <see cref="Seam"/> tells whether it draws the run.
        /// </summary>
        internal static OmsiSplineRecord Merge(IReadOnlyList<OmsiSplineChain.Segment> run)
        {
            var first = run[0].Spline;
            var last = run[run.Count - 1].Spline;
            var merged = first.Clone();
            merged.LengthMeters = run[run.Count - 1].End - run[0].Start;
            merged.IsSplineH = false;
            merged.GradientStartPercent = first.GradientAtPercent(0.0);
            merged.GradientEndPercent = last.GradientAtPercent(last.LengthMeters);
            merged.EndHeight = merged.HeightAt(merged.LengthMeters);
            merged.CantStartPercent = first.CantStartPercent;
            merged.CantEndPercent = last.CantEndPercent;
            merged.SkewEnd = last.SkewEnd;
            merged.NextId = last.NextId;
            merged.ScaleLengthMeters = null;
            merged.ScaleStartMeters = 0.0;
            return merged;
        }

        /// <summary>A copy of a spline record, so planning keeps the spline as it was while the map's records are read anew.</summary>
        internal static OmsiSplineRecord Copy(OmsiSplineRecord spline)
        {
            return spline.Clone();
        }

        private static string Int(long value) => value.ToString(CultureInfo.InvariantCulture);
        private static string Metres(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + " m";
        private static string Degrees(double value) => value.ToString("0.#", CultureInfo.InvariantCulture) + "°";
    }
}
