using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Road pieces with one mouth in the interface (ADR 106, M1 step 8): the road tool makes a T junction as a piece when its switch is on,
    /// shows the piece before the click and the height check for T and X; the tools that cannot work on a piece say so. The piece's own
    /// inspector is in <c>EditorShellRoadPieceInspector.cs</c>.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private enum PieceTee
        {
            /// <summary>The piece and the road to it are built.</summary>
            Built,

            /// <summary>The new road passes over or under the main road: no junction, the road is built without one.</summary>
            Passes,

            /// <summary>Nothing was built; the reason is shown.</summary>
            Failed
        }

        // What the last click built, for the status line after the steps are recorded.
        private OmsiRoadPieceInsertionResult pieceBuilt;
        private OmsiRoadPieceInsertionPlan pieceBuiltPlan;
        private OmsiRoadPieceInsertionPlan pieceRefused;

        // The roads a planned road passes over or under (3 m and more apart in height): no crossroads there.
        private readonly List<OmsiRoadCrossing> passingRoads = new List<OmsiRoadCrossing>();

        // The plan the road tool shows before the click, planned again only when what it depends on changed (and not faster than every 80 ms).
        private string pieceTeeKey;
        private OmsiRoadPieceInsertionPlan pieceTeePlan;
        private float pieceTeeTime = -1f;

        private bool pieceTeeRetryPending;

        private const float PieceTeeInterval = 0.08f;

        /// <summary>Drops the planned preview and what was read of pieces, after a change of the working copy (a build, an undo or redo, a rebuilt piece).</summary>
        private void ForgetPiecePlans()
        {
            pieceTeeKey = null;
            pieceTeePlan = null;
            pieceReshape = null;
            pieceLimits = null;
            pieceStationLimits = null;
            pieceDefinitions.Clear();
            pieceViews.Clear();
        }

        /// <summary>True when a road ending on another road makes a road piece there (the junctions and the piece switches are on).</summary>
        private bool UsePieceForTee => roadPanel != null && roadPanel.MakeJunctions && roadPanel.PieceJunctions && !EditingVariant;

        /// <summary>A file of the installation by its path relative to it (profiles, textures); null when it is missing.</summary>
        private byte[] ReadInstalledFile(string relativePath)
        {
            if (currentSummary == null || string.IsNullOrWhiteSpace(relativePath))
                return null;
            try
            {
                var path = OmsiRelativePath.Resolve(OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), relativePath);
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                return null;
            }
        }

        // ---- Plan and build ----

        /// <summary>
        /// The piece a road that ends on <paramref name="tee"/> would get: its mouth lies where the road meets the main road, at the angle the
        /// road arrives with, and the road's planned height at its end is checked against the main road's surface there.
        /// </summary>
        private OmsiRoadPieceInsertionPlan PlanPiece(OmsiSplinePoint tee, OmsiRoadPlan approach)
        {
            var size = currentSummary.TileSizeMeters;
            OmsiMapGeometry.GetLocalFrameAt(tee.Spline, tee.Distance, out var centre, out _);
            var mouth = OmsiMapGeometry.TileLocalToWorld(tee.Tile.X, tee.Tile.Y, centre.X, centre.Y, size);
            // The side road leaves the main road the way the new road came, turned round.
            var radians = (approach.EndHeadingDegrees + 180.0) * Math.PI / 180.0;
            return OmsiRoadPieceInsertion.Plan(currentSummary, tee.Tile, tee.Spline, tee.Distance, mouth.X + Math.Sin(radians) * 100.0, mouth.Y + Math.Cos(radians) * 100.0,
                approach.EndHeight, roadPanel.Profile, ReadInstalledFile);
        }

        /// <summary>The side road from the port to where the new road was started: its end, its height (the joined end's, or the one chosen) and its way of ending.</summary>
        private OmsiRoadRequest PieceSideRoad(OmsiMapPoint start, double? startHeight, OmsiSplineEnd startJoin)
        {
            double? endHeight = startJoin?.Height;
            if (!endHeight.HasValue && roadPanel.HeightMode == OmsiRoadHeightMode.Manual)
                endHeight = startHeight ?? roadPanel.EndHeight;
            return new OmsiRoadRequest
            {
                EndX = start.X, EndY = start.Y, EndHeight = endHeight, EndJoinHeadingDegrees = startJoin != null ? startJoin.OutwardHeadingDegrees + 180.0 : (double?)null,
                HeightMode = roadPanel.HeightMode, Shape = OmsiRoadShape.Free, MaximumPieceLength = roadPanel.PieceLength,
                GradientWarningPercent = roadPanel.GradientWarningPercent, HalfWidthMeters = RoadProfileHalfWidth(),
                ReportTerrainOverRoad = !FitTerrainForRoad(), Profile = RoadProfile()
            };
        }

        /// <summary>
        /// Makes the T junction of a road that ends on <paramref name="tee"/> as a road piece: plans it, cuts the main road, places the piece and
        /// builds the side road from its port to where the new road started; adds the steps and the road's change. The road is built from the
        /// port outwards, the other way than it was drawn.
        /// </summary>
        private PieceTee BuildPieceAtTee(OmsiMapPoint start, double? startHeading, double? startHeight, OmsiSplineEnd startJoin, OmsiMapPoint target, OmsiSplinePoint tee,
            List<object> steps, List<OmsiSplineChange> parts, out OmsiObjectRecord piece)
        {
            piece = null;
            var approach = PlanRoadBetween(start, startHeading, startHeight, startJoin?.OutwardGradientPercent, target, null, null);
            if (approach.HasErrors || approach.Pieces.Count == 0)
            {
                var error = approach.Issues.Find(issue => issue.Severity == OmsiRoadIssueSeverity.Error);
                SetStatusT("roadpiece.status.cannot", ("reason", error?.Message ?? Loc.T("roadbuild.status.no_points")));
                return PieceTee.Failed;
            }
            var plan = PlanPiece(tee, approach);
            if (plan.HeightVerdict == OmsiJunctionHeightVerdict.PassesOverOrUnder)
            {
                pieceRefused = plan;
                return PieceTee.Passes;
            }
            if (!plan.CanInsert)
            {
                SetStatusT("roadpiece.status.cannot", ("reason", PieceProblem(plan)));
                return PieceTee.Failed;
            }
            OmsiRoadPieceInsertionResult result;
            try
            {
                result = session.InsertRoadPiece(currentSummary, plan, currentProjectName, PieceSideRoad(start, startHeight, startJoin), startJoin, FitTerrainForRoad(), roadTerrain);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                SetStatusT("roadbuild.status.insert_failed", ("reason", exception.Message));
                return PieceTee.Failed;
            }
            if (!result.Succeeded)
            {
                if (result.Blockers.Count > 0)
                    SetStatus(Loc.T("roadbuild.status.cut_blocked", ("references", DescribeReferences(result.Blockers))));
                else
                    SetStatusT("roadpiece.status.cannot", ("reason", result.Problem ?? Loc.T("roadbuild.fail.not_built")));
                return PieceTee.Failed;
            }
            foreach (var step in result.Steps)
                if (step is OmsiSplineChange change)
                    RefreshSplineViews(change);
            steps.AddRange(result.Steps);
            roadPorts = null;
            piece = result.Piece;
            parts.Add(result.SideRoad);
            ApplyPiecePriorities(result.Piece, plan, steps);
            pieceBuilt = result;
            pieceBuiltPlan = plan;
            ForgetPiecePlans();
            return PieceTee.Built;
        }

        /// <summary>The main road has the right of way at a new piece, the side road gives way (as at a star junction, ADR 047).</summary>
        private void ApplyPiecePriorities(OmsiObjectRecord piece, OmsiRoadPieceInsertionPlan plan, List<object> steps)
        {
            var arm = plan.Model.Layout.Arm;
            var made = new List<OmsiJunctionArm>
            {
                new OmsiJunctionArm { HeadingDegrees = 180.0, Main = true },
                new OmsiJunctionArm { HeadingDegrees = 0.0, Main = true },
                new OmsiJunctionArm { HeadingDegrees = Math.Atan2(arm.DirectionX, arm.DirectionY) * 180.0 / Math.PI, Main = false }
            };
            ApplyMadePriorities(piece, made, steps);
        }

        /// <summary>Why a piece does not fit, with the way out when the road's pieces are too short for it.</summary>
        private static string PieceProblem(OmsiRoadPieceInsertionPlan plan)
        {
            var reason = plan.Problem ?? string.Join(" ", plan.Model?.Errors ?? new List<string>());
            return plan.SplineTooShort ? reason + Loc.T("roadpiece.hint.longer") : reason;
        }

        private string PieceBuiltStatus()
        {
            var warning = pieceBuilt.Warnings.Count > 0 ? pieceBuilt.Warnings[0] : string.Empty;
            var built = Loc.T("roadpiece.status.built", ("piece", pieceBuilt.Piece.Id), ("spline", pieceBuiltPlan.Spline.Id), ("hasWarning", warning.Length > 0 ? "yes" : "no"),
                ("warning", warning));
            if (pieceBuilt.DroppedRowObjects > 0 || pieceBuilt.MovedRowObjects > 0)
                built += Loc.T("roadpiece.status.rows", ("dropped", pieceBuilt.DroppedRowObjects), ("moved", pieceBuilt.MovedRowObjects));
            return built;
        }

        // ---- Height check for crossings and the preview ----

        /// <summary>The note a click adds for crossroads with a height difference of 0.5 m and more: the junction is made, the road is led to its height.</summary>
        private static string CrossingHeightNote(IEnumerable<OmsiRoadCrossing> crossings)
        {
            var note = string.Empty;
            foreach (var crossing in crossings)
                if (crossing.HeightVerdict == OmsiJunctionHeightVerdict.JoinsWithWarning)
                    note += Loc.T("roadpiece.cross.warn", ("id", crossing.Road.Spline.Id), ("difference", Math.Abs(crossing.HeightDifference)));
            return note;
        }

        private string PassingRoadsNote()
        {
            var note = string.Empty;
            foreach (var crossing in passingRoads)
                note += Loc.T("roadpiece.cross.passes", ("id", crossing.Road.Spline.Id), ("difference", Math.Abs(crossing.HeightDifference)),
                    ("direction", crossing.HeightDifference > 0.0 ? "over" : "under"));
            return note;
        }

        /// <summary>
        /// What the road tool says about a road that ends on another one: the piece it would make (its mouth, angle and the part of the road it replaces,
        /// with its warnings), why none fits, or that the roads are too far apart in height to join. The piece is drawn in the accent line.
        /// </summary>
        private string PieceMeetsText(OmsiRoadPlan plan, OmsiSplinePoint tee)
        {
            // The plan depends on the main road's heights and the state of the working copy too (an undo, a terrain change or another road
            // changes what is under the mouth), so the write count and the spline's heights are part of the key.
            var culture = CultureInfo.InvariantCulture;
            var key = string.Join("|", tee.Spline.Id, tee.Distance.ToString("0.0", culture), tee.Spline.LengthMeters.ToString("0.00", culture),
                plan.EndHeadingDegrees.ToString("0", culture), plan.EndHeight.ToString("0.0", culture), roadPanel.Profile,
                tee.Spline.Height.ToString("0.###", culture), tee.Spline.EndHeight.ToString("0.###", culture), tee.Spline.GradientStartPercent.ToString("0.###", culture),
                tee.Spline.GradientEndPercent.ToString("0.###", culture), session?.Workspace != null ? session.Workspace.WriteCount : 0);
            if (key != pieceTeeKey)
            {
                var now = Time.realtimeSinceStartup;
                if (pieceTeePlan != null && now - pieceTeeTime < PieceTeeInterval)
                {
                    // Planned a moment ago: the old plan stays until the pointer rests, then it is planned again. One retry waits at a time.
                    if (!pieceTeeRetryPending && mapCanvas != null)
                    {
                        pieceTeeRetryPending = true;
                        mapCanvas.schedule.Execute(() =>
                        {
                            pieceTeeRetryPending = false;
                            UpdateRoadPreview();
                        }).StartingIn((long)(PieceTeeInterval * 1000f) + 20);
                    }
                }
                else
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    pieceTeePlan = PlanPiece(tee, plan);
                    pieceTeeKey = key;
                    pieceTeeTime = Time.realtimeSinceStartup;
                    if (watch.ElapsedMilliseconds > 100)
                        Debug.Log("Junction piece preview: planned in " + watch.ElapsedMilliseconds + " ms.");
                }
            }
            var piece = pieceTeePlan;
            if (piece == null)
                return string.Empty;
            if (piece.HeightVerdict == OmsiJunctionHeightVerdict.PassesOverOrUnder)
                return Loc.T("roadpiece.preview.over", ("id", tee.Spline.Id), ("difference", Math.Abs(piece.HeightDifference)), ("direction", piece.HeightDifference > 0.0 ? "over" : "under"));
            if (!piece.CanInsert)
                return Loc.T("roadpiece.preview.cannot", ("id", tee.Spline.Id), ("reason", PieceProblem(piece)));
            ShowPieceAccent(piece);
            var text = Loc.T("roadpiece.preview.ok", ("id", tee.Spline.Id), ("side", piece.Definition.Mouths[0].Side == OmsiRoadPieceSide.Left ? "left" : "right"),
                ("angle", piece.Definition.Mouths[0].AngleDegrees), ("from", piece.CutStart), ("to", piece.CutEnd));
            foreach (var warning in piece.Warnings)
                text += Loc.T("roadpiece.warning_line", ("message", warning));
            return text;
        }

        /// <summary>Draws the part of the main road the piece replaces, the outline of its mouth and the axis of its arm.</summary>
        private void ShowPieceAccent(OmsiRoadPieceInsertionPlan plan)
        {
            if (mapCanvas == null || plan?.Model?.Layout?.MouthSurface == null)
                return;
            var size = currentSummary.TileSizeMeters;
            var lines = new List<OmsiMapPoint[]>();
            var section = new List<OmsiMapPoint>();
            var count = Math.Max(2, (int)Math.Ceiling((plan.CutEnd - plan.CutStart) / 2.0));
            for (var step = 0; step <= count; step++)
            {
                OmsiMapGeometry.GetLocalFrameAt(plan.Spline, plan.CutStart + (plan.CutEnd - plan.CutStart) * step / count, out var point, out _);
                section.Add(OmsiMapGeometry.TileLocalToWorld(plan.Tile.X, plan.Tile.Y, point.X, point.Y, size));
            }
            lines.Add(section.ToArray());
            var frame = plan.Model.Layout.Frame;
            var ring = new List<OmsiMapPoint>();
            foreach (var point in plan.Model.Layout.MouthSurface.Points)
            {
                frame.ToTile(point.X, point.Y, out var tileX, out var tileY);
                ring.Add(OmsiMapGeometry.TileLocalToWorld(plan.Tile.X, plan.Tile.Y, tileX, tileY, size));
            }
            if (ring.Count > 0)
            {
                ring.Add(ring[0]);
                lines.Add(ring.ToArray());
            }
            var origin = OmsiMapGeometry.TileLocalToWorld(plan.Tile.X, plan.Tile.Y, frame.OriginTileX, frame.OriginTileY, size);
            lines.Add(new[] { origin, plan.PortPosition });
            mapCanvas.SetRoadPreviewAccent(lines);
        }

        // ---- Pieces and the tools that cannot work on them ----

        private readonly Dictionary<string, OmsiRoadPieceDefinition> pieceDefinitions = new Dictionary<string, OmsiRoadPieceDefinition>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The definition a placed road piece's file holds, read once; null for any other object.</summary>
        private OmsiRoadPieceDefinition PieceDefinition(string assetPath)
        {
            if (currentSummary == null || !OmsiGeneratedJunction.IsMadeHere(assetPath))
                return null;
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var key = root + "|" + assetPath;
            if (!pieceDefinitions.TryGetValue(key, out var definition))
            {
                // Made objects are never overwritten (ADR 026), so what was read stays true; one just written is read from its bytes in memory.
                definition = OmsiRoadPieceEditing.Read(WrittenMadeObject(root, assetPath) ?? ReadInstalledFile(assetPath));
                pieceDefinitions[key] = definition;
            }
            return definition;
        }

        private bool IsRoadPiece(OmsiObjectRecord record)
        {
            return record != null && PieceDefinition(record.AssetPath) != null;
        }

        /// <summary>The road piece around a point, the nearest within its reach, or false.</summary>
        private bool RoadPieceAt(OmsiMapPoint point, out OmsiObjectRecord record)
        {
            record = null;
            var best = double.MaxValue;
            foreach (var tile in currentSummary.Tiles)
                foreach (var candidate in tile.Objects)
                {
                    if (!OmsiGeneratedJunction.IsMadeHere(candidate.AssetPath))
                        continue;
                    var centre = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, candidate.LocalX, candidate.LocalY, currentSummary.TileSizeMeters);
                    var distance = Distance(centre, point);
                    if (distance >= best || distance > 80.0 || PieceDefinition(candidate.AssetPath) == null)
                        continue;
                    var reach = 0.0;
                    foreach (var port in Junctions().Ports(tile, candidate, currentSummary.TileSizeMeters))
                        reach = Math.Max(reach, Distance(port.Position, centre));
                    if (distance > reach + 1.0)
                        continue;
                    best = distance;
                    record = candidate;
                }
            return record != null;
        }

        /// <summary>
        /// What a tool that works on junctions the editor made says when started on a road piece or clicked on one: the piece has no lanes,
        /// crossings or traffic lights yet (step 8 keeps them out, so none is lost when the piece is made again). Road markings work on a
        /// piece since stage E8 of its details.
        /// </summary>
        private bool SayPieceLocked(OmsiObjectRecord record, string tool)
        {
            if (record == null || !IsRoadPiece(record))
                return false;
            if (tool == "lanes")
                SetStatusT("roadpiece.locked.lanes");
            else
                SetStatusT("roadpiece.locked.signals");
            return true;
        }

        // ---- Command line ----

        /// <summary>
        /// <c>-selectPiece [id]</c> chooses the road piece (the newest one without an id) and opens the inspector at it;
        /// <c>-pieceCorner up|down|both radius flare kerb|flat|taper</c> and <c>-pieceLayer up|down|both index ends|across|follows [setback]</c>
        /// change it as the inspector's fields do and log "Piece:" with the status; <c>-pieceKind index auto|kind</c> sets the user's kind
        /// of a layer. Used for checks without clicks.
        /// </summary>
        private void RunPieceArguments(string[] args)
        {
            string Argument(string name, int offset)
            {
                var index = Array.IndexOf(args, name);
                return index >= 0 && index + offset < args.Length ? args[index + offset] : null;
            }

            if (Array.IndexOf(args, "-selectPiece") >= 0)
            {
                var wanted = int.TryParse(Argument("-selectPiece", 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : -1;
                OmsiTileSummary foundTile = null;
                OmsiObjectRecord found = null;
                foreach (var tile in currentSummary.Tiles)
                    foreach (var candidate in tile.Objects)
                        if (IsRoadPiece(candidate) && (wanted < 0 ? found == null || candidate.Id > found.Id : candidate.Id == wanted))
                        {
                            foundTile = tile;
                            found = candidate;
                        }
                if (found == null)
                    Debug.LogWarning("-selectPiece: no road piece found.");
                else
                {
                    // The piece is shaped with the Drag tool, not while a road is being drawn.
                    if (activeTool != EditorTool.Drag)
                        SetTool(EditorTool.Drag);
                    SelectObject(foundTile, found, false);
                    OpenInspector(InspectorTab.Selection, "piece");
                    Debug.Log("Piece: selected #" + found.Id + " " + found.AssetPath);
                }
            }
            if (selectedObject == null || !IsRoadPiece(selectedObject))
            {
                RunPieceHistoryArguments(args);
                return;
            }
            var holding = TileHolding(new MapSelectionItem { Tile = selectedTile, Record = selectedObject }) ?? selectedTile;
            if (Argument("-pieceCorner", 4) != null)
            {
                var which = Argument("-pieceCorner", 1);
                double.TryParse(Argument("-pieceCorner", 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var radius);
                double.TryParse(Argument("-pieceCorner", 3), NumberStyles.Float, CultureInfo.InvariantCulture, out var flare);
                var kind = (Argument("-pieceCorner", 4) ?? "kerb").ToLowerInvariant() == "flat" ? OmsiRoadPieceCornerKind.Flat
                    : Argument("-pieceCorner", 4).ToLowerInvariant() == "taper" ? OmsiRoadPieceCornerKind.Taper : OmsiRoadPieceCornerKind.Kerb;
                ApplyPieceChange(holding, selectedObject, definition =>
                {
                    foreach (var corner in CornersOf(definition, which != "down", which != "up"))
                    {
                        corner.Radius = radius;
                        corner.Flare = flare;
                        corner.Kind = kind;
                    }
                }, Loc.T("roadpiece.step.corner_radius", ("id", selectedObject.Id)));
                Debug.Log("Piece: " + statusLabel?.text);
            }
            if (Argument("-pieceLayer", 3) != null)
            {
                var which = Argument("-pieceLayer", 1);
                int.TryParse(Argument("-pieceLayer", 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index);
                var word = (Argument("-pieceLayer", 3) ?? "ends").ToLowerInvariant();
                var behaviour = word.StartsWith("across", StringComparison.Ordinal) ? OmsiLayerBehaviour.ContinuesAcross
                    : word.StartsWith("follow", StringComparison.Ordinal) ? OmsiLayerBehaviour.FollowsCorner : OmsiLayerBehaviour.EndsAtCorner;
                double.TryParse(Argument("-pieceLayer", 4), NumberStyles.Float, CultureInfo.InvariantCulture, out var setback);
                ApplyPieceChange(holding, selectedObject, definition =>
                {
                    foreach (var settings in LayerSettingsOf(definition, which != "down", which != "up"))
                        SetLayerBehaviour(definition, settings, index, behaviour, setback);
                }, Loc.T("roadpiece.step.layer_behaviour", ("id", selectedObject.Id)));
                Debug.Log("Piece: " + statusLabel?.text);
            }
            if (Argument("-pieceKind", 2) != null && int.TryParse(Argument("-pieceKind", 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kindIndex))
            {
                var word = Argument("-pieceKind", 2);
                ApplyPieceChange(holding, selectedObject, definition =>
                {
                    if (OmsiCrossSectionLayers.TryKind(word, out var chosen))
                        definition.MainKinds.SetKind(kindIndex, chosen);
                    else
                        definition.MainKinds.Kinds.Remove(kindIndex);
                }, Loc.T("roadpiece.step.layer_kind", ("id", selectedObject.Id)));
                Debug.Log("Piece: " + statusLabel?.text);
            }
            RunPieceAngleArgument(args);
            RunPieceStationArgument(args);
            RunPieceHistoryArguments(args);
        }

        /// <summary><c>-pieceUndo [n]</c> and <c>-pieceRedo [n]</c> step through the history after the arguments above; "Piece undo:" and "Piece redo:" go to the log.</summary>
        private void RunPieceHistoryArguments(string[] args)
        {
            string Argument(string name)
            {
                var index = Array.IndexOf(args, name);
                return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
            }

            if (Array.IndexOf(args, "-pieceUndo") >= 0)
                for (var undo = int.TryParse(Argument("-pieceUndo"), out var undoCount) ? undoCount : 1; undo > 0; undo--)
                {
                    StepHistory(undoSteps, redoSteps, true);
                    Debug.Log("Piece undo: " + statusLabel?.text);
                }
            if (Array.IndexOf(args, "-pieceRedo") >= 0)
                for (var redo = int.TryParse(Argument("-pieceRedo"), out var redoCount) ? redoCount : 1; redo > 0; redo--)
                {
                    StepHistory(redoSteps, undoSteps, false);
                    Debug.Log("Piece redo: " + statusLabel?.text);
                }
        }
    }
}
