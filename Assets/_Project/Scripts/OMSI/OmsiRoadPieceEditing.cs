using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>Why a change of a placed road piece cannot be made, for a front end to name in its own language; the English text stays in <see cref="OmsiRoadPieceEdit.Problem"/>.</summary>
    public enum OmsiRoadPieceProblem
    {
        None,

        /// <summary>The piece was made by a newer version; shown, not changed.</summary>
        ReadOnly,

        /// <summary>The piece has no mouth.</summary>
        NoMouth,

        /// <summary>A profile is not in the installation; <see cref="OmsiRoadPieceEdit.ProblemDetail"/> is its path.</summary>
        ProfileMissing,

        /// <summary>The piece cannot be laid out as it is; the detail is the layout's own findings (English).</summary>
        CannotLayOut,

        /// <summary>The change or the changed definition is not valid, or the changed piece cannot be built; the detail is the finding (English).</summary>
        Invalid
    }

    /// <summary>
    /// What changing a placed road piece would do (ADR 106, M1 step 8): the piece as stored, the piece as edited and built again,
    /// and whether the side road's port stays where it is. Nothing is written for it.
    /// </summary>
    public sealed class OmsiRoadPieceEdit
    {
        internal OmsiRoadPieceEdit()
        {
        }

        /// <summary>The definition as the placed piece's .sco holds it.</summary>
        public OmsiRoadPieceDefinition Stored { get; internal set; }

        /// <summary>The definition with the change applied; null when the piece cannot be read or is read-only.</summary>
        public OmsiRoadPieceDefinition Edited { get; internal set; }

        /// <summary>The piece built from <see cref="Edited"/>, to place with <see cref="OmsiMapSession.RebuildRoadPiece"/>; null when it was not built.</summary>
        public OmsiRoadPieceModel Model { get; internal set; }

        /// <summary>The piece as stored, built again unchanged; null when even that failed.</summary>
        public OmsiRoadPieceModel Reference { get; internal set; }

        /// <summary>Why the change cannot be made, or null (English).</summary>
        public string Problem { get; internal set; }

        /// <summary>The kind of <see cref="Problem"/>, to translate it.</summary>
        public OmsiRoadPieceProblem ProblemKind { get; internal set; }

        /// <summary>What the kind needs to be said: a profile path or the findings of the layout; empty when there is none.</summary>
        public string ProblemDetail { get; internal set; } = string.Empty;

        /// <summary>How far the port moved in metres and by how many degrees it turned; the side road is joined there.</summary>
        public double PortShiftMeters { get; internal set; }

        public double PortTurnDegrees { get; internal set; }

        public bool PortMoved => PortShiftMeters > PortToleranceMeters || PortTurnDegrees > PortToleranceDegrees;

        /// <summary>The port may drift this far before the side road no longer meets it (ADR 024: 5 cm, 1°).</summary>
        public const double PortToleranceMeters = 0.05;

        public const double PortToleranceDegrees = 1.0;

        public bool CanApply => Problem == null && Model != null && Model.IsBuilt && !PortMoved;

        /// <summary>The findings of the built piece (warnings of the layout, the layers and the paths), in the order they were found.</summary>
        public IReadOnlyList<string> Warnings => Model != null ? (IReadOnlyList<string>)Model.Warnings : new string[0];
    }

    /// <summary>A connection point of a placed piece that its joined spline end no longer meets (<see cref="OmsiRoadPieceEditing.CheckPorts"/>).</summary>
    public sealed class OmsiRoadPiecePortMismatch
    {
        /// <summary>0 the piece's start, 1 its end, 2 the port of the mouth.</summary>
        public int ConnectionIndex { get; internal set; }

        public bool IsPort => ConnectionIndex >= 2;

        /// <summary>How far the spline end lies from the connection point in plan.</summary>
        public double OffsetMeters { get; internal set; }

        /// <summary>How far the spline end lies above the connection point (negative below).</summary>
        public double HeightMeters { get; internal set; }

        /// <summary>By how many degrees the spline leaves off the connection's heading.</summary>
        public double TurnDegrees { get; internal set; }
    }

    /// <summary>
    /// Reads and changes road pieces that were placed earlier (ADR 106, M1 step 8). A placed piece keeps everything it needs as free
    /// text in its .sco (<see cref="OmsiRoadPieceDefinition"/>), so it can be made again without the spline it was cut from: the
    /// main road is rebuilt as a section of its own, from the piece's start, with the heights, gradients, cant and chain it was
    /// cut with. The piece's mesh lies in the object's frame, so it does not depend on where the section lies.
    /// </summary>
    public static class OmsiRoadPieceEditing
    {
        /// <summary>The definition in the bytes of a .sco, or null when they hold no road piece or its lines cannot be read.</summary>
        public static OmsiRoadPieceDefinition Read(byte[] scoBytes)
        {
            if (scoBytes == null)
                return null;
            var text = OmsiTextFile.Decode(scoBytes);
            if (OmsiGeneratedObjects.KindOf(text) != OmsiGeneratedObjectKind.RoadPiece)
                return null;
            try
            {
                return OmsiRoadPieceDefinition.Parse(text);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>A separate copy of a definition, to change without changing the one it was made from.</summary>
        public static OmsiRoadPieceDefinition Copy(OmsiRoadPieceDefinition definition)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            return OmsiRoadPieceDefinition.Parse(definition.Write());
        }

        /// <summary>
        /// The main road of a piece as a spline of its own that starts where the piece starts: straight or an arc of the piece's
        /// radius, with the piece's heights, gradients, cant, skew and chain offset at both ends.
        /// </summary>
        public static OmsiSplineRecord MainSpline(OmsiRoadPieceDefinition definition)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            var length = definition.Length;
            // A spline_h climbs exactly to its end height; a plain spline reaches the height its two gradients give. Both agree when the end
            // height is the one the gradients give, so the form only matters when they differ.
            var plain = definition.StartHeight + length * (definition.StartGradient + definition.EndGradient) / 200.0;
            return new OmsiSplineRecord
            {
                AssetPath = definition.ProfilePath, Id = (int)(definition.SplineId ?? 0L), LocalX = 0.0, LocalY = 0.0, HeadingDegrees = 0.0,
                LengthMeters = length, RadiusMeters = definition.Radius, Height = definition.StartHeight, EndHeight = definition.EndHeight,
                GradientStartPercent = definition.StartGradient, GradientEndPercent = definition.EndGradient, CantStartPercent = definition.StartCant,
                CantEndPercent = definition.EndCant, SkewStart = definition.StartSkew, SkewEnd = definition.EndSkew,
                IsSplineH = Math.Abs(definition.EndHeight - plain) > 1e-6, IsMirrored = definition.Mirrored, ChainOffset = definition.ChainOffset
            };
        }

        /// <summary>
        /// Makes a placed piece again with a change. The piece is built unchanged first, to learn where its port lies and how long its
        /// arm is; the arm is then kept at that length (<see cref="OmsiRoadPieceMouth.ArmLength"/>), so changed corners do not move the
        /// port the side road is joined to. When the change moves the port after all (the arm cannot be kept), <see cref="OmsiRoadPieceEdit.PortMoved"/>
        /// says so and the piece must not be put in place.
        /// </summary>
        /// <param name="stored">The definition of the placed piece (<see cref="Read"/>).</param>
        /// <param name="change">Changes the copy of the definition it is given.</param>
        /// <param name="readFile">Reads a file by its path relative to the installation (profiles, textures); null when it is missing.</param>
        public static OmsiRoadPieceEdit Plan(OmsiRoadPieceDefinition stored, Action<OmsiRoadPieceDefinition> change, Func<string, byte[]> readFile,
            string friendlyName = null)
        {
            if (stored == null)
                throw new ArgumentNullException(nameof(stored));
            if (change == null)
                throw new ArgumentNullException(nameof(change));
            if (readFile == null)
                throw new ArgumentNullException(nameof(readFile));
            var result = new OmsiRoadPieceEdit { Stored = stored };
            if (!CanBuild(stored, readFile, result, out var mainSli, out var sideSli))
                return result;

            // The unchanged piece: its arm and port are what the side road is joined to.
            var reference = Build(Local(Copy(stored)), mainSli, sideSli, readFile, friendlyName, stored);
            result.Reference = reference;
            if (!reference.IsBuilt)
            {
                result.Problem = "The piece cannot be laid out as it is: " + string.Join(" ", reference.Errors);
                result.ProblemKind = OmsiRoadPieceProblem.CannotLayOut;
                result.ProblemDetail = string.Join(" ", reference.Errors);
                return result;
            }
            var edited = Copy(stored);
            try
            {
                change(edited);
            }
            catch (ArgumentException exception)
            {
                result.Problem = exception.Message;
                result.ProblemKind = OmsiRoadPieceProblem.Invalid;
                result.ProblemDetail = exception.Message;
                return result;
            }
            if (!Validated(result, edited))
                return result;
            var local = Local(Copy(edited));
            if (!local.Mouths[0].ArmLength.HasValue)
                local.Mouths[0].ArmLength = reference.Layout.Arm.Length;
            // The file keeps the stations of the spline the piece was cut from; the arm length stays as it was made, unless the user fixed one.
            if (!BuildEdited(result, stored, edited, local, mainSli, sideSli, readFile, friendlyName))
                return result;

            // The port: where the side road starts and how it leaves, in the piece's frame; the object stays where it stands.
            var before = reference.Layout.Arm;
            var after = result.Model.Layout.Arm;
            var dx = after.Port.X - before.Port.X;
            var dy = after.Port.Y - before.Port.Y;
            var dh = after.Port.H - before.Port.H;
            result.PortShiftMeters = Math.Sqrt(dx * dx + dy * dy + dh * dh);
            result.PortTurnDegrees = Math.Abs(OmsiRoadPlanner.Normalize((after.PortHeadingRadians - before.PortHeadingRadians) * 180.0 / Math.PI));
            return result;
        }

        /// <summary>Sets <paramref name="edited"/> on the result and checks it; false with the findings as the problem when it is not valid.</summary>
        internal static bool Validated(OmsiRoadPieceEdit result, OmsiRoadPieceDefinition edited)
        {
            result.Edited = edited;
            var errors = edited.Validate();
            if (errors.Count == 0)
                return true;
            result.Problem = string.Join(" ", errors);
            result.ProblemKind = OmsiRoadPieceProblem.Invalid;
            result.ProblemDetail = result.Problem;
            return false;
        }

        /// <summary>
        /// Builds the edited piece from <paramref name="local"/> (<see cref="Local"/> of a copy of <paramref name="edited"/>, its arm length as
        /// the caller wants it) and keeps the stations of the stored piece in its file; false with the build's errors as the problem.
        /// </summary>
        internal static bool BuildEdited(OmsiRoadPieceEdit result, OmsiRoadPieceDefinition stored, OmsiRoadPieceDefinition edited, OmsiRoadPieceDefinition local,
            byte[] mainSli, byte[] sideSli, Func<string, byte[]> readFile, string friendlyName)
        {
            var model = Build(local, mainSli, sideSli, readFile, friendlyName, AsKept(edited, stored));
            result.Model = model;
            if (!model.IsBuilt)
            {
                result.Problem = string.Join(" ", model.Errors);
                result.ProblemKind = OmsiRoadPieceProblem.Invalid;
                result.ProblemDetail = result.Problem;
                return false;
            }
            KeepStations(model, stored);
            return true;
        }

        /// <summary>The file of a piece made again keeps the stations of the spline the piece was cut from.</summary>
        private static void KeepStations(OmsiRoadPieceModel model, OmsiRoadPieceDefinition stored)
        {
            var final = OmsiRoadPieceDefinition.Parse(model.Generated.Sco);
            final.StartStation = stored.StartStation;
            final.EndStation = stored.EndStation;
            model.Generated.Sco = final.WriteInto(model.Generated.Sco);
            model.Definition = final;
        }

        /// <summary>
        /// Only the layout of a definition as a section of its own (<see cref="Local"/>), without building the piece: outline, corners, arm and
        /// port, for a preview (ADR 106, G1). The definition itself is not changed.
        /// </summary>
        internal static OmsiRoadPieceLayout LayOut(OmsiRoadPieceDefinition definition, byte[] mainSli, byte[] sideSli)
        {
            var local = Local(Copy(definition));
            return OmsiRoadPieceGenerator.LayOut(local, mainSli, sideSli, MainSpline(local));
        }

        /// <summary>
        /// Makes a placed piece again with other road markings (ADR 044 at road pieces), in one build: markings change nothing of the
        /// piece's layout, so its port and its path keys stay as they are and no reference build is needed (<see cref="OmsiRoadPieceEdit.Reference"/>
        /// stays null, the port's shift and turn 0). The arm keeps the length the definition gives it.
        /// </summary>
        /// <param name="stored">The definition of the placed piece (<see cref="Read"/>).</param>
        /// <param name="markings">The piece's markings from now on; a copy is taken.</param>
        /// <param name="cutEdgeLine">Whether the main road's own edge line is cut at the mouth (<see cref="OmsiRoadPieceMouth.CutsEdgeLine"/>); null keeps the stored choice.</param>
        /// <param name="readFile">Reads a file by its path relative to the installation (profiles, textures); null when it is missing.</param>
        public static OmsiRoadPieceEdit PlanMarkings(OmsiRoadPieceDefinition stored, OmsiMarkingSet markings, bool? cutEdgeLine, Func<string, byte[]> readFile,
            string friendlyName = null)
        {
            if (stored == null)
                throw new ArgumentNullException(nameof(stored));
            if (markings == null)
                throw new ArgumentNullException(nameof(markings));
            if (readFile == null)
                throw new ArgumentNullException(nameof(readFile));
            var result = new OmsiRoadPieceEdit { Stored = stored };
            if (!CanBuild(stored, readFile, result, out var mainSli, out var sideSli))
                return result;
            var edited = Copy(stored);
            edited.SetMarkings(markings);
            if (cutEdgeLine.HasValue)
                edited.Mouths[0].CutsEdgeLine = cutEdgeLine;
            result.Edited = edited;
            var model = Build(Local(Copy(edited)), mainSli, sideSli, readFile, friendlyName, AsKept(edited, stored));
            result.Model = model;
            if (!model.IsBuilt)
            {
                result.Problem = "The piece cannot be laid out as it is: " + string.Join(" ", model.Errors);
                result.ProblemKind = OmsiRoadPieceProblem.CannotLayOut;
                result.ProblemDetail = string.Join(" ", model.Errors);
                return result;
            }
            KeepStations(model, stored);
            return result;
        }

        /// <summary>
        /// The placed piece built as stored, for the markings tool to take its anchors and surface from
        /// (<see cref="OmsiRoadPieceMarkingFrame.Of"/>); null when a profile is missing or the piece is read-only, as <see cref="BuildStored"/>.
        /// </summary>
        public static OmsiRoadPieceModel MarkingModel(OmsiRoadPieceDefinition stored, Func<string, byte[]> readFile)
        {
            return BuildStored(stored, readFile);
        }

        /// <summary>
        /// Whether a stored piece can be built at all: not read-only, with a mouth and both profiles in the installation; else the
        /// problem is set on <paramref name="result"/>.
        /// </summary>
        internal static bool CanBuild(OmsiRoadPieceDefinition stored, Func<string, byte[]> readFile, OmsiRoadPieceEdit result, out byte[] mainSli, out byte[] sideSli)
        {
            mainSli = sideSli = null;
            if (stored.IsReadOnly)
            {
                result.Problem = "The piece was made by a newer version of OMSI MapWorks; it is not changed.";
                result.ProblemKind = OmsiRoadPieceProblem.ReadOnly;
                return false;
            }
            if (stored.Mouths.Count == 0)
            {
                result.Problem = "The piece has no mouth.";
                result.ProblemKind = OmsiRoadPieceProblem.NoMouth;
                return false;
            }
            mainSli = readFile(stored.ProfilePath);
            sideSli = readFile(stored.Mouths[0].ProfilePath);
            if (mainSli == null || sideSli == null)
            {
                result.Problem = "The profile " + (mainSli == null ? stored.ProfilePath : stored.Mouths[0].ProfilePath) + " was not found in the installation.";
                result.ProblemKind = OmsiRoadPieceProblem.ProfileMissing;
                result.ProblemDetail = mainSli == null ? stored.ProfilePath : stored.Mouths[0].ProfilePath;
                return false;
            }
            return true;
        }

        /// <summary>
        /// The placed piece built again unchanged, for what it says about itself: the findings of its layout, layers and paths. Null when a profile
        /// is missing or the piece is read-only; the model's errors say why when it cannot be laid out.
        /// </summary>
        public static OmsiRoadPieceModel BuildStored(OmsiRoadPieceDefinition stored, Func<string, byte[]> readFile)
        {
            if (stored == null)
                throw new ArgumentNullException(nameof(stored));
            if (readFile == null)
                throw new ArgumentNullException(nameof(readFile));
            if (stored.IsReadOnly || stored.Mouths.Count == 0)
                return null;
            var mainSli = readFile(stored.ProfilePath);
            var sideSli = readFile(stored.Mouths[0].ProfilePath);
            return mainSli == null || sideSli == null ? null : Build(Local(Copy(stored)), mainSli, sideSli, readFile, null, stored);
        }

        /// <summary>A copy of an edited definition with the stations of the stored one, as the edited piece's file keeps them.</summary>
        private static OmsiRoadPieceDefinition AsKept(OmsiRoadPieceDefinition edited, OmsiRoadPieceDefinition stored)
        {
            var kept = Copy(edited);
            kept.StartStation = stored.StartStation;
            kept.EndStation = stored.EndStation;
            return kept;
        }

        /// <summary>The definition for a section of its own: stations from 0 to the piece's length, the mouth's station unchanged (it counts from the start).</summary>
        internal static OmsiRoadPieceDefinition Local(OmsiRoadPieceDefinition definition)
        {
            var length = definition.Length;
            definition.StartStation = 0.0;
            definition.EndStation = length;
            return definition;
        }

        /// <param name="placed">The definition as the placed piece keeps it, before <see cref="Local"/>: its markings wear after its stations
        /// on the spline it was cut from (<see cref="OmsiMarkingWear.SeedOf(OmsiRoadPieceDefinition)"/>), as when it was made.</param>
        private static OmsiRoadPieceModel Build(OmsiRoadPieceDefinition local, byte[] mainSli, byte[] sideSli, Func<string, byte[]> readFile, string friendlyName,
            OmsiRoadPieceDefinition placed)
        {
            return OmsiRoadPieceGenerator.Build(local, mainSli, sideSli, MainSpline(local), null, friendlyName, null, readFile, OmsiMarkingWear.SeedOf(placed));
        }

        /// <summary>
        /// The layers on the mouth's side of the main road, from the carriageway outwards, as the piece's definition classifies them
        /// (with the user's kinds), each with the behaviour at either corner as the definition says.
        /// </summary>
        public static List<OmsiCrossSectionLayer> MouthSideLayers(OmsiRoadPieceDefinition definition, byte[] mainSli)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            if (mainSli == null)
                throw new ArgumentNullException(nameof(mainSli));
            var layers = OmsiCrossSectionLayers.Classify(OmsiSplineProfile.Parse(mainSli, definition.ProfilePath ?? string.Empty), OmsiRoadTypeStore.Read(mainSli),
                definition.Mirrored, definition.MainKinds);
            return definition.Mouths.Count > 0 && definition.Mouths[0].Side == OmsiRoadPieceSide.Left ? layers.LeftSide : layers.RightSide;
        }

        /// <summary>A spline end this close to a connection point counts as joined to it; farther away, the connection is left open.</summary>
        public const double PortSearchMeters = 0.5;

        /// <summary>A joined spline end may lie this far from its connection point, in plan or in height, before it no longer meets it.</summary>
        public const double PortMatchMeters = 0.02;

        /// <summary>A joined spline end may leave this many degrees off the connection's heading before a wedge shows.</summary>
        public const double PortMatchDegrees = 0.1;

        /// <summary>
        /// The connection points of a placed piece (its start, its end and the port, <see cref="OmsiRoadPieceModel.Connections"/> of
        /// <paramref name="model"/>, the piece built from its stored definition) that a spline end of <paramref name="splines"/> is joined to
        /// (within <see cref="PortSearchMeters"/>) but no longer meets: off by more than <see cref="PortMatchMeters"/> in plan or height, or by
        /// more than <see cref="PortMatchDegrees"/> in heading (a spline starting there leaves along the connection, one ending there arrives
        /// against it). The splines lie in the piece's tile (tile-local coordinates); open connection points are not reported.
        /// </summary>
        public static List<OmsiRoadPiecePortMismatch> CheckPorts(OmsiRoadPieceModel model, OmsiObjectRecord piece, IEnumerable<OmsiSplineRecord> splines)
        {
            if (model == null)
                throw new ArgumentNullException(nameof(model));
            if (piece == null)
                throw new ArgumentNullException(nameof(piece));
            if (splines == null)
                throw new ArgumentNullException(nameof(splines));
            var result = new List<OmsiRoadPiecePortMismatch>();
            var turn = piece.HeadingDegrees * Math.PI / 180.0;
            double sin = Math.Sin(turn), cos = Math.Cos(turn);
            var ends = new List<(double X, double Y, double Height, double Heading, bool Start)>();
            foreach (var spline in splines)
            {
                if (spline == null)
                    continue;
                foreach (var start in new[] { true, false })
                {
                    var distance = start ? 0.0 : spline.LengthMeters;
                    OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var point, out var heading);
                    ends.Add((point.X, point.Y, spline.HeightAt(distance), heading * 180.0 / Math.PI, start));
                }
            }
            for (var index = 0; index < model.Connections.Count; index++)
            {
                var connection = model.Connections[index];
                var x = piece.LocalX + connection.X * cos + connection.Y * sin;
                var y = piece.LocalY - connection.X * sin + connection.Y * cos;
                var height = piece.Height + connection.Height;
                var heading = piece.HeadingDegrees + connection.HeadingDegrees;
                // Several ends may lie within the search radius (a parallel lane, a track): the connection is fine if any of them
                // meets it; otherwise it is reported against the closest candidate, where a metre of offset weighs like ten degrees.
                var matched = false;
                var best = -1;
                var bestScore = double.MaxValue;
                double bestDistance = 0.0, bestRise = 0.0, bestTurn = 0.0;
                for (var end = 0; end < ends.Count && !matched; end++)
                {
                    var found = ends[end];
                    var distance = Math.Sqrt((found.X - x) * (found.X - x) + (found.Y - y) * (found.Y - y));
                    if (distance > PortSearchMeters)
                        continue;
                    var turnDegrees = Math.Abs(OmsiRoadPlanner.Normalize(found.Heading - heading - (found.Start ? 0.0 : 180.0)));
                    var rise = found.Height - height;
                    if (distance <= PortMatchMeters && Math.Abs(rise) <= PortMatchMeters && turnDegrees <= PortMatchDegrees)
                    {
                        matched = true;
                        continue;
                    }
                    var score = distance + Math.Abs(rise) + turnDegrees / 10.0;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = end;
                        bestDistance = distance;
                        bestRise = rise;
                        bestTurn = turnDegrees;
                    }
                }
                if (matched || best < 0)
                    continue;
                result.Add(new OmsiRoadPiecePortMismatch
                {
                    ConnectionIndex = index, OffsetMeters = bestDistance, HeightMeters = bestRise, TurnDegrees = bestTurn
                });
            }
            return result;
        }

        /// <summary>A number as the inspector shows it: invariant, up to two decimals.</summary>
        public static string Format(double value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
