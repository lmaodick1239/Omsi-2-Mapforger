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
    /// Changing the angle of a road piece's mouth (ADR 106, G1 interface): a round handle on the piece's arm turns the side road about the mouth
    /// (5 degree steps, Alt for free), the inspector has a field for the angle, and <c>-pieceAngle</c> does the same without clicks. The
    /// logic (<see cref="OmsiRoadPieceReshape"/>, <see cref="OmsiMapSession.ReshapeRoadPiece"/>) puts the change and the side road led to the
    /// moved port in one undo step; this file only plans the preview, throttles it, and says why a change is refused.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private const float PieceAngleInterval = 0.08f;
        private const double PieceAngleStep = 5.0;

        /// <summary>The state of one drag of the angle handle: prepared once when it starts.</summary>
        private sealed class PieceAngleDrag
        {
            public OmsiRoadPieceReshape Reshape;
            public OmsiRoadPieceAngleLimits Limits;
            public OmsiMapPoint Pivot;

            /// <summary>+1 when a turn of the pointer clockwise makes the angle wider, otherwise -1 (depends on the side of the mouth).</summary>
            public double Sign;

            public double StartHeading;
            public double StartAngle;
            public double Angle;
            public double LastShown = double.NaN;
            public float LastTime = -1f;
            public bool RetryPending;
            public bool Active = true;
            public string LimitNote;
            public string LastNote;
        }

        private PieceAngleDrag pieceAngleDrag;

        // The reshape prepared for the selected piece, for the handle and the inspector; dropped with the other piece plans after any change.
        private OmsiRoadPieceReshape pieceReshape;

        // The working copy (writes) and the history it was prepared at: a change by the spline tool pushes history without forgetting the plans.
        private int pieceReshapeWrites = -1;
        private long pieceReshapeHistory = -1;

        // The angle limits of pieceReshape, found once (the search lays the piece out many times).
        private OmsiRoadPieceAngleLimits pieceLimits;

        // True from a refused grab of the angle handle until its release or Esc: the map is in the arm drag, the reason stays in the status line.
        private bool pieceAngleGrabRefused;

        /// <summary>
        /// Prepares the piece (not cached: the map is read for its side road); null for an object that is no road piece. Made through the
        /// session, so the preparation is bound to the working copy as it is now and refused once anything was written since.
        /// </summary>
        private OmsiRoadPieceReshape PrepareReshape(OmsiTileSummary tile, OmsiObjectRecord item)
        {
            if (currentSummary == null || session == null || tile == null || item == null || !IsRoadPiece(item))
                return null;
            return session.PrepareRoadPieceReshape(currentSummary, tile, item, ReadInstalledFile);
        }

        /// <summary>The prepared piece for the handle and the inspector, kept until the working copy changes or the preparation was applied.</summary>
        private OmsiRoadPieceReshape ReshapeOf(OmsiTileSummary tile, OmsiObjectRecord item)
        {
            if (pieceReshape != null && IsPieceReshapeCurrent(pieceReshape) && ReferenceEquals(pieceReshape.Piece, item))
                return pieceReshape;
            pieceLimits = null;
            pieceReshapeWrites = session?.Workspace != null ? session.Workspace.WriteCount : -1;
            pieceReshapeHistory = historyVersion;
            pieceReshape = PrepareReshape(tile, item);
            return pieceReshape;
        }

        /// <summary>True while <paramref name="reshape"/> is the kept preparation, was not applied and nothing was written or pushed to the history since.</summary>
        private bool IsPieceReshapeCurrent(OmsiRoadPieceReshape reshape)
        {
            return reshape != null && ReferenceEquals(reshape, pieceReshape) && !reshape.IsSpent && session?.Workspace != null &&
                   pieceReshapeWrites == session.Workspace.WriteCount && pieceReshapeHistory == historyVersion &&
                   string.Equals(reshape.AssetPath, reshape.Piece.AssetPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The angle limits of a prepared piece, found once per preparation; slow ones go to the player log.</summary>
        private OmsiRoadPieceAngleLimits LimitsOf(OmsiRoadPieceReshape reshape)
        {
            if (reshape == null || !reshape.CanReshape)
                return null;
            if (ReferenceEquals(reshape, pieceReshape) && pieceLimits != null)
                return pieceLimits;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var limits = reshape.AngleLimits();
            if (watch.ElapsedMilliseconds > 50)
                Debug.Log("Junction piece angle limits: found in " + watch.ElapsedMilliseconds + " ms.");
            if (ReferenceEquals(reshape, pieceReshape))
                pieceLimits = limits;
            return limits;
        }

        // ---- The handle ----

        /// <summary>Where the angle handle of the selected road piece sits: on its arm axis a little inside the port, as the arm handles of a junction do; null when none.</summary>
        private OmsiMapPoint? PieceAngleHandle(MapSelectionItem selected)
        {
            var tile = TileHolding(selected) ?? selected.Tile;
            var reshape = ReshapeOf(tile, selected.Record);
            if (reshape == null || !reshape.CanReshape || reshape.Port == null)
                return null;
            var centre = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, selected.Record.LocalX, selected.Record.LocalY, currentSummary.TileSizeMeters);
            var port = reshape.Port;
            var length = Math.Sqrt((port.Position.X - centre.X) * (port.Position.X - centre.X) + (port.Position.Y - centre.Y) * (port.Position.Y - centre.Y));
            var inset = Math.Min(3.0, length / 3.0);
            var radians = port.OutwardHeadingDegrees * Math.PI / 180.0;
            return new OmsiMapPoint(port.Position.X - Math.Sin(radians) * inset, port.Position.Y - Math.Cos(radians) * inset);
        }

        /// <summary>The angle handle was grabbed: prepares the piece, its limits and which way the pointer turns the angle. False when the selection is no road piece.</summary>
        private bool StartPieceAngleDrag()
        {
            pieceAngleDrag = null;
            pieceAngleGrabRefused = false;
            var selected = selection.Count == 1 ? selection[0] : null;
            if (selected?.Record == null || !IsRoadPiece(selected.Record))
                return false;
            var tile = TileHolding(selected) ?? selected.Tile;
            var reshape = ReshapeOf(tile, selected.Record);
            if (reshape == null)
                return false;
            pieceAngleGrabRefused = true;
            if (!reshape.CanReshape)
            {
                SetStatusT("roadpiece.angle.refused", ("id", selected.Record.Id), ("reason", ReshapeProblemText(reshape.ProblemKind, reshape.ProblemDetail, reshape.Problem)));
                ToneStatus(StatusTone.Error);
                return true;
            }
            var limits = LimitsOf(reshape);
            var current = reshape.AngleDegrees;
            if (!limits.PlacedAngleLaysOut)
            {
                SetStatusT("roadpiece.angle.not_layable", ("id", selected.Record.Id));
                ToneStatus(StatusTone.Warning);
                return true;
            }
            var probe = current + 1.0 <= limits.MaximumDegrees + 1e-9 ? current + 1.0 : current - 1.0;
            if (probe < limits.MinimumDegrees - 1e-9)
            {
                SetStatusT("roadpiece.angle.no_room", ("id", selected.Record.Id));
                ToneStatus(StatusTone.Warning);
                return true;
            }
            var sign = 1.0;
            var shifted = reshape.PlanPreview(null, probe);
            if (shifted.Port != null)
            {
                var turn = OmsiRoadPlanner.Normalize(shifted.Port.OutwardHeadingDegrees - reshape.Port.OutwardHeadingDegrees);
                sign = turn * (probe - current) >= 0.0 ? 1.0 : -1.0;
            }
            pieceAngleGrabRefused = false;
            pieceAngleDrag = new PieceAngleDrag
            {
                Reshape = reshape, Limits = limits, Sign = sign, StartHeading = reshape.Port.OutwardHeadingDegrees, StartAngle = current, Angle = current,
                Pivot = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, selected.Record.LocalX, selected.Record.LocalY, currentSummary.TileSizeMeters)
            };
            return true;
        }

        /// <summary>The angle the pointer asks for: in steps of 5 degrees, free with Alt, kept within what the piece can be laid out with.</summary>
        private static double PieceAngleAt(PieceAngleDrag drag, double x, double y, bool alt, out bool atLowerLimit, out bool atUpperLimit)
        {
            atLowerLimit = false;
            atUpperLimit = false;
            var dx = x - drag.Pivot.X;
            var dy = y - drag.Pivot.Y;
            // Right at the mouth the direction is not defined; the angle stays.
            if (dx * dx + dy * dy < 1.0)
                return drag.Angle;
            var wanted = drag.StartAngle + drag.Sign * OmsiRoadPlanner.Normalize(OmsiRoadPlanner.ChordHeading(drag.Pivot.X, drag.Pivot.Y, x, y) - drag.StartHeading);
            // In steps from the angle the piece has, so a click without a move keeps it (62.3 degrees is not snapped to 60).
            if (!alt)
                wanted = drag.StartAngle + Math.Round((wanted - drag.StartAngle) / PieceAngleStep) * PieceAngleStep;
            atLowerLimit = wanted < drag.Limits.MinimumDegrees - 1e-6;
            atUpperLimit = wanted > drag.Limits.MaximumDegrees + 1e-6;
            return drag.Limits.Clamp(wanted);
        }

        /// <summary>
        /// While the angle handle is dragged: the outline of the mouth and the arm axis in the selection colour, the piece leading the side road to the
        /// new port, and in the status line the angle, how far the side road is cut back and what is wrong. Planned at most every 80 ms, the last
        /// position once the pointer rests. On release the change is made as one undo step, unless the plan has errors.
        /// </summary>
        private void PreviewPieceAngle(double x, double y, bool commit, bool alt)
        {
            var drag = pieceAngleDrag;
            if (drag == null || mapCanvas == null)
                return;
            var angle = PieceAngleAt(drag, x, y, alt, out var atLower, out var atUpper);
            drag.Angle = angle;
            if (commit)
            {
                drag.Active = false;
                pieceAngleDrag = null;
                mapCanvas.ClearRoadPreview();
                // Released without a turn: nothing is made (no undo step, no cut side road).
                if (Math.Abs(angle - drag.StartAngle) < 1e-6)
                {
                    SetStatusT("roadpiece.angle.keeps", ("id", drag.Reshape.Piece.Id), ("angle", drag.StartAngle));
                    return;
                }
                ApplyPieceAngle(drag.Reshape.Tile, drag.Reshape.Piece, drag.Reshape, angle);
                return;
            }
            var limitNote = atLower ? Loc.T("roadpiece.angle.limit_min", ("limit", drag.Limits.MinimumDegrees))
                : atUpper ? Loc.T("roadpiece.angle.limit_max", ("limit", drag.Limits.MaximumDegrees)) : null;
            drag.LimitNote = limitNote;
            if (Time.realtimeSinceStartup - drag.LastTime >= PieceAngleInterval || drag.LastTime < 0f)
            {
                ShowPieceAnglePreview(drag);
                return;
            }
            // Planned a moment ago: the last position is planned when the pointer rests (one retry waits at a time).
            if (!drag.RetryPending)
            {
                drag.RetryPending = true;
                mapCanvas.schedule.Execute(() =>
                {
                    drag.RetryPending = false;
                    if (drag.Active && pieceAngleDrag == drag)
                        ShowPieceAnglePreview(drag);
                }).StartingIn((long)(PieceAngleInterval * 1000f) + 20);
            }
        }

        private void ShowPieceAnglePreview(PieceAngleDrag drag)
        {
            drag.LastTime = Time.realtimeSinceStartup;
            var reshape = drag.Reshape;
            var angle = drag.Angle;
            // The same angle and note as shown: nothing to plan or draw again.
            if (angle == drag.LastShown && string.Equals(drag.LimitNote, drag.LastNote, StringComparison.Ordinal))
                return;
            drag.LastNote = drag.LimitNote;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var plan = reshape.PlanPreview(null, angle);
            if (watch.ElapsedMilliseconds > 100)
                Debug.Log("Junction piece angle preview: planned in " + watch.ElapsedMilliseconds + " ms.");
            drag.LastShown = angle;
            var size = currentSummary.TileSizeMeters;
            var tile = reshape.Tile;
            var accent = new List<OmsiMapPoint[]>();
            var layout = plan.Layout;
            if (layout?.MouthSurface != null)
            {
                var ring = new List<OmsiMapPoint>();
                // The layout's points are in the object's frame (as the port helper has them): turned with the object, put at its place.
                foreach (var point in layout.MouthSurface.Points)
                    ring.Add(OmsiRoadPieceReshape.PieceToWorld(point, tile, reshape.Piece, size));
                if (ring.Count > 0)
                {
                    ring.Add(ring[0]);
                    accent.Add(ring.ToArray());
                }
            }
            if (plan.Port != null)
                accent.Add(new[] { drag.Pivot, plan.Port.Position });
            var pieces = new List<OmsiMapPoint[]>();
            var issues = new List<OmsiRoadIssue>();
            if (plan.Lead != null)
            {
                issues.AddRange(plan.Lead.Piece.Issues);
                foreach (var piece in plan.Lead.Piece.Pieces)
                {
                    var count = Math.Max(2, (int)Math.Ceiling(piece.LengthMeters / 2.0));
                    var points = new OmsiMapPoint[count + 1];
                    for (var step = 0; step <= count; step++)
                    {
                        piece.PointAt(piece.LengthMeters * step / count, out var pointX, out var pointY, out _);
                        points[step] = new OmsiMapPoint(pointX, pointY);
                    }
                    pieces.Add(points);
                }
            }
            // The lead is drawn first (it replaces the accent lines), then the outline and the axis on top.
            mapCanvas.SetRoadPreview(pieces, !plan.HasErrors, issues, null, null);
            mapCanvas.SetRoadPreviewAccent(accent);
            // Back at the angle the piece has: nothing would change, the side road stays as it is.
            if (plan.IsUnchanged)
            {
                SetStatusT("roadpiece.angle.keeps", ("id", reshape.Piece.Id), ("angle", angle));
                return;
            }
            var warning = plan.Warnings.Count > 0 ? plan.Warnings[0] : string.Empty;
            var text = Loc.T("roadpiece.angle.drag", ("id", reshape.Piece.Id), ("angle", angle), ("hasSide", plan.Lead != null ? "yes" : "no"), ("cut", plan.CutMeters),
                ("hasWarning", warning.Length > 0 ? "yes" : "no"), ("warning", warning));
            if (drag.LimitNote != null)
                text += " " + drag.LimitNote;
            if (plan.HasErrors)
                text += " " + ReshapeProblemText(plan.ProblemKind, plan.ProblemDetail, plan.Problem);
            SetStatus(text);
            if (plan.HasErrors)
                ToneStatus(StatusTone.Error);
            else if (warning.Length > 0)
                ToneStatus(StatusTone.Warning);
        }

        /// <summary>Esc or a lost pointer: the drag ends, nothing changes. False when no angle drag was running.</summary>
        private bool CancelPieceAngleDrag()
        {
            if (pieceAngleGrabRefused)
            {
                // The grab was refused and said why: the reason stays.
                pieceAngleGrabRefused = false;
                return true;
            }
            var drag = pieceAngleDrag;
            if (drag == null)
                return false;
            drag.Active = false;
            pieceAngleDrag = null;
            mapCanvas?.ClearRoadPreview();
            SetStatusT("roadpiece.angle.cancelled");
            return true;
        }

        // ---- Making the change ----

        /// <summary>
        /// Turns the mouth of a road piece to <paramref name="angle"/> and leads its side road to the moved port, as one undo step. The piece is
        /// prepared again when none is given (the map may have changed). Stays as it is, with the reason in the status line, when the angle is
        /// the same, the piece cannot be laid out with it, or the side road cannot be led (rows, tracks or rules on the cut part).
        /// </summary>
        private void ApplyPieceAngle(OmsiTileSummary tile, OmsiObjectRecord item, OmsiRoadPieceReshape reshape, double angle)
        {
            if (currentSummary == null || item == null || tile == null)
                return;
            if (!CanEditObjects || !CanEdit)
            {
                SetStatus(ReadOnlyMessage("readonly.action.edit_it"));
                return;
            }
            // A preparation that was applied once, or kept across a write or a step, is stale; a new one is made from the map as it is now,
            // with the record found again by its id (an undo may have read the tile anew).
            if (reshape != null && !IsPieceReshapeCurrent(reshape))
                reshape = null;
            if (reshape == null)
            {
                if (!tile.Objects.Contains(item))
                {
                    // Found again by its id; the arguments are only replaced when it was found (the search leaves null in its outs otherwise).
                    var wantedId = item.Id;
                    if (!FindPieceAgain(wantedId, out var foundTile, out var foundItem))
                    {
                        SetStatusT("roadpiece.angle.gone", ("id", wantedId));
                        ToneStatus(StatusTone.Warning);
                        return;
                    }
                    tile = foundTile;
                    item = foundItem;
                }
                reshape = ReshapeOf(tile, item);
            }
            if (reshape == null)
                return;
            var plan = reshape.Plan(null, angle);
            if (plan.IsUnchanged)
            {
                SetStatusT("roadpiece.angle.keeps", ("id", item.Id), ("angle", reshape.AngleDegrees));
                return;
            }
            if (plan.HasErrors)
            {
                var reason = ReshapeProblemText(plan.ProblemKind, plan.ProblemDetail, plan.Problem);
                if (plan.ProblemKind == OmsiRoadPieceReshapeProblem.CannotLayOut && reshape.AngleLimits() is OmsiRoadPieceAngleLimits limits)
                    reason = angle < limits.MinimumDegrees ? Loc.T("roadpiece.angle.limit_min", ("limit", limits.MinimumDegrees))
                        : angle > limits.MaximumDegrees ? Loc.T("roadpiece.angle.limit_max", ("limit", limits.MaximumDegrees)) : reason;
                SetStatusT("roadpiece.angle.refused", ("id", item.Id), ("reason", reason));
                RenderInspector();
                ToneStatus(StatusTone.Error);
                return;
            }
            OmsiRoadPieceReshapeResult result;
            try
            {
                result = session.ReshapeRoadPiece(currentSummary, reshape, plan, currentProjectName);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                ForgetPiecePlans();
                RefreshAfterChange(null);
                SetStatusT("roadpiece.status.failed", ("id", item.Id), ("reason", exception.Message));
                ToneStatus(StatusTone.Error);
                return;
            }
            if (!result.Succeeded)
            {
                if (result.IsUnchanged)
                    SetStatusT("roadpiece.angle.keeps", ("id", item.Id), ("angle", reshape.AngleDegrees));
                else if (result.References.Count > 0)
                    SetStatusT("roadpiece.angle.stays_roads", ("id", item.Id), ("references", DescribeReferences(result.References)));
                else if (result.Blockers.Count > 0)
                    SetStatusT("roadpiece.status.blocked", ("id", item.Id), ("reasons", string.Join("; ", result.Blockers)));
                else
                    SetStatusT("roadpiece.angle.refused", ("id", item.Id), ("reason", result.Problem ?? string.Empty));
                RenderInspector();
                ToneStatus(StatusTone.Warning);
                return;
            }
            ForgetPiecePlans();
            RememberMadeObject(OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), result.Written);
            foreach (var step in result.Steps)
                if (step is OmsiSplineChange change)
                    RefreshSplineViews(change);
            roadPorts = null;
            // The piece has a new object file, which the outlines made when the map opened do not have: without its outline the map draws no selection frame.
            EnsureOutline(item.AssetPath);
            PushSteps(new List<object>(result.Steps), Loc.T("roadpiece.step.angle", ("id", item.Id)));
            var notes = new List<string>(plan.Warnings);
            notes.AddRange(result.Warnings);
            SetStatusT("roadpiece.angle.changed", ("id", item.Id), ("from", reshape.AngleDegrees), ("to", plan.AngleDegrees), ("hasSide", plan.Lead != null ? "yes" : "no"),
                ("cut", plan.CutMeters), ("hasWarning", notes.Count > 0 ? "yes" : "no"), ("warning", notes.Count > 0 ? notes[0] : string.Empty));
            if (notes.Count > 0)
                ToneStatus(StatusTone.Warning);
        }

        /// <summary>Finds the road piece with this id in the map as it is now.</summary>
        private bool FindPieceAgain(int id, out OmsiTileSummary tile, out OmsiObjectRecord item)
        {
            tile = null;
            item = null;
            if (currentSummary == null)
                return false;
            foreach (var candidate in currentSummary.Tiles)
                foreach (var record in candidate.Objects)
                    if (record.Id == id && IsRoadPiece(record))
                    {
                        tile = candidate;
                        item = record;
                        return true;
                    }
            return false;
        }

        /// <summary>Why the angle cannot be changed, in the interface language; findings of the layout and the planner come from the OMSI module in English.</summary>
        private static string ReshapeProblemText(OmsiRoadPieceReshapeProblem kind, string detail, string english)
        {
            switch (kind)
            {
                case OmsiRoadPieceReshapeProblem.NotAPiece: return Loc.T("roadpiece.angle.problem.not_a_piece");
                case OmsiRoadPieceReshapeProblem.ReadOnly: return Loc.T("roadpiece.problem.readonly");
                case OmsiRoadPieceReshapeProblem.NoMouth: return Loc.T("roadpiece.problem.no_mouth");
                case OmsiRoadPieceReshapeProblem.ProfileMissing: return Loc.T("roadpiece.profile_missing", ("path", detail));
                case OmsiRoadPieceReshapeProblem.AngleOutOfRange: return Loc.T("roadpiece.angle.problem.out_of_range", ("angle", detail));
                case OmsiRoadPieceReshapeProblem.StationNotSupported: return Loc.T("roadpiece.angle.problem.station");
                case OmsiRoadPieceReshapeProblem.CannotLayOut: return Loc.T("roadpiece.problem.cannot_lay_out", ("detail", detail));
                case OmsiRoadPieceReshapeProblem.CannotBuild: return Loc.T("roadpiece.angle.problem.cannot_build", ("detail", detail));
                case OmsiRoadPieceReshapeProblem.SideRoadTooShort: return Loc.T("roadpiece.angle.problem.side_short");
                case OmsiRoadPieceReshapeProblem.SideRoadCannotBeLed: return Loc.T("roadpiece.angle.problem.side_led", ("detail", detail));
                default: return english ?? string.Empty;
            }
        }

        // ---- The inspector field ----

        /// <summary>The angle of the mouth as a number field with the range the piece can be laid out with; Enter or leaving the field applies it.</summary>
        private void AddPieceAngle(VisualElement body, OmsiTileSummary tile, OmsiObjectRecord item, double angle, bool canEdit)
        {
            var reshape = ReshapeOf(tile, item);
            var canReshape = reshape != null && reshape.CanReshape;
            // Shown to three decimals like the other fields, also when the context menu focuses it; left as shown it applies nothing.
            var field = AddEditField(body, "roadpiece.field.angle", angle, false);
            LocBindings.TitledTooltip(field, "roadpiece.field.angle", "roadpiece.field.angle.tooltip");
            HookPieceNumber(field, Loc.T("roadpiece.field.angle"), () => PieceDefinition(item.AssetPath)?.Mouths[0].AngleDegrees ?? angle,
                value => ApplyPieceAngle(tile, item, null, value));
            // The limits are searched by laying the piece out many times: a frame later, so the selection shows at once (kept for the preparation).
            var rangeHost = new VisualElement();
            rangeHost.AddToClassList("inspector-note-whole");
            body.Add(rangeHost);
            void ShowLimits(OmsiRoadPieceAngleLimits limits)
            {
                var laysOut = limits.PlacedAngleLaysOut;
                field.SetEnabled(canEdit && laysOut);
                rangeHost.Clear();
                if (!laysOut)
                    AddPieceNote(rangeHost, Loc.T("roadpiece.angle.not_layable", ("id", item.Id)), false);
                else
                    AddPieceNote(rangeHost, Loc.T("roadpiece.angle.range", ("min", limits.MinimumDegrees), ("max", limits.MaximumDegrees)), true);
            }
            if (canReshape)
            {
                if (ReferenceEquals(reshape, pieceReshape) && pieceLimits != null)
                    ShowLimits(pieceLimits);
                else
                {
                    field.SetEnabled(false);
                    rangeHost.schedule.Execute(() =>
                    {
                        // The inspector may have been drawn again, or the map changed, in the meantime.
                        if (rangeHost.panel == null || !IsPieceReshapeCurrent(reshape))
                            return;
                        ShowLimits(LimitsOf(reshape));
                    });
                }
            }
            else if (reshape != null)
            {
                field.SetEnabled(false);
                AddPieceNote(body, ReshapeProblemText(reshape.ProblemKind, reshape.ProblemDetail, reshape.Problem), true);
            }
            else
                field.SetEnabled(false);
            // Findings of the preparation (several road ends at the port, a side road that does not meet it exactly) in English from the OMSI module.
            if (canReshape && reshape.Warnings.Count > 0)
                AddPieceNote(body, reshape.Warnings[0], false);
        }

        // ---- Command line ----

        /// <summary><c>-pieceAngle degrees</c> turns the mouth of the selected road piece as the field does and logs "Piece:" with the status.</summary>
        private void RunPieceAngleArgument(string[] args)
        {
            var index = Array.IndexOf(args, "-pieceAngle");
            if (index < 0 || index + 1 >= args.Length || selectedObject == null || !IsRoadPiece(selectedObject))
                return;
            if (!double.TryParse(args[index + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees))
            {
                Debug.LogWarning("-pieceAngle: " + args[index + 1] + " is no number.");
                return;
            }
            var holding = TileHolding(new MapSelectionItem { Tile = selectedTile, Record = selectedObject }) ?? selectedTile;
            ApplyPieceAngle(holding, selectedObject, null, degrees);
            Debug.Log("Piece: " + statusLabel?.text);
        }
    }
}
