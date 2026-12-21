using System;
using System.Globalization;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Moving the mouth of a road piece along the main road (ADR 106, G2 interface): a diamond handle at the mouth point slides it (steps of
    /// 0.5 m from where it was, Alt for free steps of 0.1 m), the inspector has a field for the station next to the angle, and
    /// <c>-pieceStation</c> does the same without clicks. The logic (<see cref="OmsiRoadPieceReshape"/>) moves the object along the main road
    /// and leads the side road to the moved port in one undo step; this file only plans the preview, throttles it and says why a change is
    /// refused. The change is applied with <see cref="ApplyPieceReshape"/> of the angle file.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private const float PieceStationInterval = 0.08f;
        private const double PieceStationStep = 0.5;
        private const double PieceStationFreeStep = 0.1;

        /// <summary>The state of one drag of the station handle: prepared once when it starts.</summary>
        private sealed class PieceStationDrag
        {
            public OmsiRoadPieceReshape Reshape;
            public OmsiRoadPieceStationLimits Limits;

            /// <summary>The main road's frame at the placed station: maps a point beside the piece to its station.</summary>
            public OmsiRoadPieceFrame Frame;

            public OmsiMapPoint Origin;
            public double HeadingDegrees;
            public double StartStation;

            /// <summary>The station at the press point minus the mouth's station: how far from the mouth the handle was taken (0 without a pointer).</summary>
            public double GrabOffset;
            public double Station;
            public double LastShown = double.NaN;
            public float LastTime = -1f;
            public bool RetryPending;
            public bool Active = true;
            public string LimitNote;
            public string LastNote;
        }

        private PieceStationDrag pieceStationDrag;

        // The station limits of pieceReshape at its placed angle, found once (the search lays the piece out many times).
        private OmsiRoadPieceStationLimits pieceStationLimits;

        // ---- The handle ----

        /// <summary>Where the station handle of the selected road piece sits: at the mouth point, on the main carriageway's edge on the mouth's side; null when none.</summary>
        private OmsiMapPoint? PieceStationHandle(MapSelectionItem selected)
        {
            var tile = TileHolding(selected) ?? selected.Tile;
            var reshape = ReshapeOf(tile, selected.Record);
            if (reshape == null || !reshape.CanReshape)
                return null;
            var origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, selected.Record.LocalX, selected.Record.LocalY, currentSummary.TileSizeMeters);
            // Drawn a little across the main road, towards the side road (the object's x axis, as PieceStationAt reads it), so the handle does not
            // sit on the object's origin: dragging the object there and the move arrows stay free. Along the main road it stays on the mouth's station.
            var radians = selected.Record.HeadingDegrees * Math.PI / 180.0;
            double sideX = Math.Cos(radians), sideY = -Math.Sin(radians);
            var port = reshape.Port;
            if (port != null && (port.Position.X - origin.X) * sideX + (port.Position.Y - origin.Y) * sideY < 0.0)
            {
                sideX = -sideX;
                sideY = -sideY;
            }
            return new OmsiMapPoint(origin.X + sideX * PieceStationHandleOffset, origin.Y + sideY * PieceStationHandleOffset);
        }

        /// <summary>How far the station handle is drawn from the object's origin, across the main road into the piece, in metres.</summary>
        private const double PieceStationHandleOffset = 2.0;

        /// <summary>A handle of the selected road piece was grabbed: 0 is the round angle handle, 1 the diamond that slides the mouth. False when the selection is no road piece.</summary>
        private bool StartPieceHandleDrag(int handle)
        {
            pieceStationDrag = null;
            return handle == 1 ? StartPieceStationDrag() : StartPieceAngleDrag();
        }

        /// <summary>The station limits of a prepared piece at its placed angle, found once per preparation; slow ones go to the player log.</summary>
        private OmsiRoadPieceStationLimits StationLimitsOf(OmsiRoadPieceReshape reshape)
        {
            if (reshape == null || !reshape.CanReshape)
                return null;
            if (ReferenceEquals(reshape, pieceReshape) && pieceStationLimits != null)
                return pieceStationLimits;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var limits = reshape.StationLimits();
            if (watch.ElapsedMilliseconds > 100)
                Debug.Log("Junction piece station limits: found in " + watch.ElapsedMilliseconds + " ms.");
            if (ReferenceEquals(reshape, pieceReshape))
                pieceStationLimits = limits;
            return limits;
        }

        /// <summary>The station handle was grabbed: prepares the piece, its limits and the main road's frame. False when the selection is no road piece.</summary>
        private bool StartPieceStationDrag()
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
                SetStatusT("roadpiece.station.refused", ("id", selected.Record.Id), ("reason", ReshapeProblemText(reshape.ProblemKind, reshape.ProblemDetail, reshape.Problem)));
                ToneStatus(StatusTone.Error);
                return true;
            }
            var limits = StationLimitsOf(reshape);
            // The placed piece laid out once: its frame turns a pointer position into a station along the (maybe curved) main road.
            var frame = limits != null && limits.PlacedStationLaysOut ? reshape.PlanPreview(null, null).Layout?.Frame : null;
            if (frame == null)
            {
                SetStatusT("roadpiece.station.not_layable", ("id", selected.Record.Id));
                ToneStatus(StatusTone.Warning);
                return true;
            }
            if (limits.MaximumStation - limits.MinimumStation < PieceStationFreeStep)
            {
                SetStatusT("roadpiece.station.no_room", ("id", selected.Record.Id));
                ToneStatus(StatusTone.Warning);
                return true;
            }
            pieceAngleGrabRefused = false;
            pieceStationDrag = new PieceStationDrag
            {
                Reshape = reshape, Limits = limits, Frame = frame, StartStation = reshape.Station, Station = reshape.Station, HeadingDegrees = selected.Record.HeadingDegrees,
                Origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, selected.Record.LocalX, selected.Record.LocalY, currentSummary.TileSizeMeters)
            };
            if (mapCanvas != null && mapCanvas.ArmGrabbed)
                pieceStationDrag.GrabOffset = PieceStationAlong(pieceStationDrag, mapCanvas.ArmGrabPoint.X, mapCanvas.ArmGrabPoint.Y) - pieceStationDrag.StartStation;
            return true;
        }

        /// <summary>The station of a world point projected onto the main road (only along it), before any snapping.</summary>
        private static double PieceStationAlong(PieceStationDrag drag, double x, double y)
        {
            // The object's frame: y along the main road at the mouth, x to its right; the frame's curve coordinates give the station.
            var radians = drag.HeadingDegrees * Math.PI / 180.0;
            double dx = x - drag.Origin.X, dy = y - drag.Origin.Y;
            var localX = dx * Math.Cos(radians) - dy * Math.Sin(radians);
            var localY = dx * Math.Sin(radians) + dy * Math.Cos(radians);
            drag.Frame.ToCurve(localX, localY, out var along, out _);
            return along;
        }

        /// <summary>
        /// The station the pointer asks for: its place projected onto the main road (only along it), in steps of 0.5 m from the station the mouth
        /// had, free with Alt in steps of 0.1 m, kept within what the piece can be laid out with.
        /// </summary>
        private static double PieceStationAt(PieceStationDrag drag, double x, double y, bool alt, out bool atLowerLimit, out bool atUpperLimit)
        {
            var along = PieceStationAlong(drag, x, y) - drag.GrabOffset;
            var step = alt ? PieceStationFreeStep : PieceStationStep;
            // In steps from the station the mouth has, so a click without a move keeps it (18.37 m is not snapped to 18.5 m). The handle is
            // taken anywhere on its disc: the offset of the press point from the mouth's station is taken off, so the diamond moves with the pointer.
            var wanted = drag.StartStation + Math.Round((along - drag.StartStation) / step) * step;
            atLowerLimit = wanted < drag.Limits.MinimumStation - 1e-6;
            atUpperLimit = wanted > drag.Limits.MaximumStation + 1e-6;
            return drag.Limits.Clamp(wanted);
        }

        /// <summary>
        /// While the station handle is dragged: the outline of the mouth and the arm axis in the selection colour, the piece leading the side
        /// road to the new port, and in the status line the station, how far the side road is cut back and what is wrong. Planned at most every
        /// 80 ms, the last position once the pointer rests. On release the change is made as one undo step, unless the plan has errors.
        /// </summary>
        private void PreviewPieceStation(double x, double y, bool commit, bool alt)
        {
            var drag = pieceStationDrag;
            if (drag == null || mapCanvas == null)
                return;
            var station = PieceStationAt(drag, x, y, alt, out var atLower, out var atUpper);
            drag.Station = station;
            if (commit)
            {
                drag.Active = false;
                pieceStationDrag = null;
                mapCanvas.ClearRoadPreview();
                // Released without a move (within the drag threshold of the press point, or back at the station): nothing is made (no undo step, no cut side road).
                if (mapCanvas.ArmGrabbed && !mapCanvas.ArmDragMoved || Math.Abs(station - drag.StartStation) < 1e-6)
                {
                    SetStatusT("roadpiece.station.keeps", ("id", drag.Reshape.Piece.Id), ("station", drag.StartStation));
                    return;
                }
                ApplyPieceReshape(drag.Reshape.Tile, drag.Reshape.Piece, drag.Reshape, station, null);
                return;
            }
            drag.LimitNote = atLower ? Loc.T("roadpiece.station.limit_min", ("limit", drag.Limits.MinimumStation))
                : atUpper ? Loc.T("roadpiece.station.limit_max", ("limit", drag.Limits.MaximumStation)) : null;
            if (Time.realtimeSinceStartup - drag.LastTime >= PieceStationInterval || drag.LastTime < 0f)
            {
                ShowPieceStationPreview(drag);
                return;
            }
            // Planned a moment ago: the last position is planned when the pointer rests (one retry waits at a time).
            if (!drag.RetryPending)
            {
                drag.RetryPending = true;
                mapCanvas.schedule.Execute(() =>
                {
                    drag.RetryPending = false;
                    if (drag.Active && pieceStationDrag == drag)
                        ShowPieceStationPreview(drag);
                }).StartingIn((long)(PieceStationInterval * 1000f) + 20);
            }
        }

        private void ShowPieceStationPreview(PieceStationDrag drag)
        {
            drag.LastTime = Time.realtimeSinceStartup;
            var reshape = drag.Reshape;
            var station = drag.Station;
            // The same station and note as shown: nothing to plan or draw again.
            if (station == drag.LastShown && string.Equals(drag.LimitNote, drag.LastNote, StringComparison.Ordinal))
                return;
            drag.LastNote = drag.LimitNote;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var plan = reshape.PlanPreview(station, null);
            if (watch.ElapsedMilliseconds > 100)
                Debug.Log("Junction piece station preview: planned in " + watch.ElapsedMilliseconds + " ms.");
            drag.LastShown = station;
            DrawPieceReshapePreview(reshape, plan);
            // Back at the station the mouth has: nothing would change, the side road stays as it is.
            if (plan.IsUnchanged)
            {
                SetStatusT("roadpiece.station.keeps", ("id", reshape.Piece.Id), ("station", station));
                return;
            }
            var warning = plan.Warnings.Count > 0 ? plan.Warnings[0] : string.Empty;
            var text = Loc.T("roadpiece.station.drag", ("id", reshape.Piece.Id), ("station", station), ("sign", plan.StationShiftMeters < 0.0 ? "minus" : "plus"),
                ("shift", Math.Abs(plan.StationShiftMeters)), ("hasSide", plan.Lead != null ? "yes" : "no"), ("cut", plan.CutMeters),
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

        /// <summary>Esc or a lost pointer: the drag ends, nothing changes. False when no station drag was running.</summary>
        private bool CancelPieceStationDrag()
        {
            var drag = pieceStationDrag;
            if (drag == null)
                return false;
            drag.Active = false;
            pieceStationDrag = null;
            mapCanvas?.ClearRoadPreview();
            SetStatusT("roadpiece.station.cancelled");
            return true;
        }

        // ---- The inspector field ----

        /// <summary>The station of the mouth as a number field with the range the piece can be laid out with; Enter or leaving the field applies it.</summary>
        private void AddPieceStation(VisualElement body, OmsiTileSummary tile, OmsiObjectRecord item, double station, bool canEdit)
        {
            var reshape = ReshapeOf(tile, item);
            var canReshape = reshape != null && reshape.CanReshape;
            var field = AddEditField(body, "roadpiece.field.station", station, false);
            LocBindings.TitledTooltip(field, "roadpiece.field.station", "roadpiece.field.station.tooltip");
            HookPieceNumber(field, Loc.T("roadpiece.field.station"), () => PieceDefinition(item.AssetPath)?.Mouths[0].Station ?? station,
                value => ApplyPieceReshape(tile, item, null, value, null));
            // The limits are searched by laying the piece out many times: a frame later, so the selection shows at once (kept for the preparation).
            var rangeHost = new VisualElement();
            rangeHost.AddToClassList("inspector-note-whole");
            body.Add(rangeHost);
            void ShowLimits(OmsiRoadPieceStationLimits limits)
            {
                var laysOut = limits != null && limits.PlacedStationLaysOut;
                field.SetEnabled(canEdit && laysOut);
                rangeHost.Clear();
                if (!laysOut)
                    AddPieceNote(rangeHost, Loc.T("roadpiece.station.not_layable", ("id", item.Id)), false);
                else
                    AddPieceNote(rangeHost, Loc.T("roadpiece.station.range", ("min", limits.MinimumStation), ("max", limits.MaximumStation)), true);
            }

            if (canReshape)
            {
                if (ReferenceEquals(reshape, pieceReshape) && pieceStationLimits != null)
                    ShowLimits(pieceStationLimits);
                else
                {
                    field.SetEnabled(false);
                    rangeHost.schedule.Execute(() =>
                    {
                        // The inspector may have been drawn again, or the map changed, in the meantime.
                        if (rangeHost.panel == null || !IsPieceReshapeCurrent(reshape))
                            return;
                        ShowLimits(StationLimitsOf(reshape));
                    });
                }
            }
            else
                field.SetEnabled(false);
        }

        // ---- Command line ----

        /// <summary><c>-pieceStation metres</c> moves the mouth of the selected road piece as the field does and logs "Piece:" with the status.</summary>
        private void RunPieceStationArgument(string[] args)
        {
            var index = Array.IndexOf(args, "-pieceStation");
            if (index < 0 || index + 1 >= args.Length || selectedObject == null || !IsRoadPiece(selectedObject))
                return;
            if (!double.TryParse(args[index + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var metres))
            {
                Debug.LogWarning("-pieceStation: " + args[index + 1] + " is no number.");
                return;
            }
            var holding = TileHolding(new MapSelectionItem { Tile = selectedTile, Record = selectedObject }) ?? selectedTile;
            ApplyPieceReshape(holding, selectedObject, null, metres, null);
            Debug.Log("Piece: " + statusLabel?.text);
        }
    }
}
