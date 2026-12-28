using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Free marking points of a star junction in the markings tool (ADR 106, details of the mouths): a click on free carriageway sets a
    /// point that snaps onto an anchor, a place across the arm, a row or a line of the markings (Shift sets it freely); a point is
    /// selected, dragged and deleted, and lines and areas take it as an anchor like the anchors of the arms.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        /// <summary>A snap that takes longer than this many milliseconds goes to the log.</summary>
        private const double SlowSnapMilliseconds = 5.0;

        /// <summary>A point snapped onto an edge lies on it; the guide finds the edge's direction within this many metres of the point.</summary>
        private const double MarkingEdgeGuideReach = 0.001;

        // The frame of the marked junction and the markings as the file holds them, with the points; the anchors, pieces and anchor
        // colours derive from them (or, while a point is dragged, from the set with the point moved).
        private IOmsiMarkingFrame markingFrame;
        private OmsiMarkingSet markingSet;
        private readonly List<MapCanvasElement.MarkingAnchorKind> markingAnchorKinds = new List<MapCanvasElement.MarkingAnchorKind>();

        // The selected point's key, or null; it is also the start of the next line, so a click on an anchor draws from it.
        private string markingPointKey;

        // Shift at the last click of the map, and a Shift the command line forces for its simulated clicks.
        private bool roadClickShift;
        private bool? markingForcedShift;

        // A point being dragged: its key, whether it moved past the click threshold, where it would land and what the plan says.
        private string markingDragKey;
        private bool markingDragMoved;
        private OmsiMarkingSnap markingDragSnap;
        private string markingDragPlan = string.Empty;
        private bool markingDragProblem;

        // What snapping cost, for the log.
        private int markingSnapCount;
        private double markingSnapTotalMilliseconds;
        private double markingSnapMaxMilliseconds;
        private int markingPreviewCount;
        private double markingPreviewTotalMilliseconds;
        private double markingPreviewMaxMilliseconds;

        // What a point may snap to, worked out once and held: for the markings as they are (hover and click), keyed by the frame and set
        // they were made for, and for a drag, from the set without the dragged point, until it is dropped or cancelled. The set is never
        // changed in place (every edit works on a copy and replaces it), so another frame or set instance is what invalidates the cache.
        private OmsiMarkingSnapTargets markingSnapTargets;
        private OmsiMarkingSnapTargets markingDragTargets;

        private bool MarkingDragging => markingDragKey != null && markingDragMoved;

        /// <summary>The snap targets of the markings as they are, made again only when the frame or the set is another one.</summary>
        private OmsiMarkingSnapTargets CurrentMarkingSnapTargets()
        {
            if (markingFrame == null || markingSet == null)
                return null;
            if (markingSnapTargets == null || !ReferenceEquals(markingSnapTargets.Frame, markingFrame) || !ReferenceEquals(markingSnapTargets.Set, markingSet))
                markingSnapTargets = OmsiJunctionMarkings.SnapTargets(markingFrame, markingSet);
            return markingSnapTargets;
        }

        /// <summary>The snap targets for dragging the point with this key: the markings without it, so it does not snap onto itself or its lines.</summary>
        private OmsiMarkingSnapTargets DragSnapTargets(string key)
        {
            if (markingDragTargets == null)
            {
                var without = markingSet.Copy();
                without.RemovePoint(key);
                markingDragTargets = OmsiJunctionMarkings.SnapTargets(markingFrame, without);
            }
            return markingDragTargets;
        }

        private void ReleaseMarkingSnapTargets()
        {
            markingSnapTargets = null;
            markingDragTargets = null;
        }

        private bool MarkingShiftHeld => markingForcedShift ?? (mapCanvas != null && mapCanvas.PointerShift);

        private void WireMarkingPointEvents()
        {
            mapCanvas.RoadClickedWithShift += (x, y, shift) => roadClickShift = shift;
            mapCanvas.MarkingPointDragStarted += StartMarkingPointDrag;
            mapCanvas.MarkingPointDragged += QueueMarkingPointDrag;
            mapCanvas.MarkingPointDropped += DropMarkingPoint;
            mapCanvas.MarkingPointDragCancelled += CancelMarkingPointDrag;
        }

        /// <summary>Shift pressed or released without the pointer moving shows the plan of the markings tool anew (snapped or free).</summary>
        private void WireMarkingShiftKeys(VisualElement root)
        {
            root.RegisterCallback<KeyDownEvent>(evt => OnMarkingShiftKey(evt.keyCode, true), TrickleDown.TrickleDown);
            root.RegisterCallback<KeyUpEvent>(evt => OnMarkingShiftKey(evt.keyCode, false), TrickleDown.TrickleDown);
        }

        private void OnMarkingShiftKey(KeyCode key, bool pressed)
        {
            if ((key != KeyCode.LeftShift && key != KeyCode.RightShift) || mapCanvas == null || activeTool != EditorTool.Markings ||
                mapCanvas.PointerShift == pressed)
                return;
            mapCanvas.SetPointerShift(pressed);
            if (roadPointer.HasValue && !MarkingDragging)
                UpdateMarkingPreview();
        }

        /// <summary>Reads the anchors, their world places, heights and colours and the pieces of the lines from a set of markings.</summary>
        private void LoadMarkingAnchors(OmsiMarkingSet set, bool withPieces = true, IReadOnlyList<OmsiMarkingAnchor> crossings = null)
        {
            markingAnchors = crossings != null ? OmsiJunctionMarkings.AllAnchors(markingFrame, set, crossings) : OmsiJunctionMarkings.AllAnchors(markingFrame, set);
            // The pieces are what clicks pick; a dragged point's preview needs none and they cost the most to cut.
            markingPieces = withPieces ? OmsiJunctionMarkings.Pieces(markingFrame, markingAnchors, set.Lines) : new List<OmsiMarkingPiece>();
            markingAnchorPoints.Clear();
            markingAnchorHeights.Clear();
            markingAnchorKinds.Clear();
            foreach (var anchor in markingAnchors)
            {
                markingAnchorPoints.Add(ObjectToWorld(markingTile, markingJunction, anchor.X, anchor.Y));
                markingAnchorHeights.Add(markingJunction.Height + anchor.Height + OmsiJunctionMarkings.Lift);
                var snapped = anchor.IsFree && set.Points.Find(candidate => candidate.Key == anchor.Key)?.SnapPlace != null;
                markingAnchorKinds.Add(!anchor.IsFree ? MapCanvasElement.MarkingAnchorKind.Anchor
                    : snapped ? MapCanvasElement.MarkingAnchorKind.SnappedPoint : MapCanvasElement.MarkingAnchorKind.FreePoint);
            }
            // The start of the next line is held by index, which the anchors' number and order change under (a point's lines are split at crossings).
            if (markingPointKey != null)
                markingFrom = markingAnchors.FindIndex(candidate => candidate.Key == markingPointKey);
        }

        /// <summary>Lets go of a selected point, which is no longer what the panel shows.</summary>
        private void ReleaseMarkingPoint()
        {
            if (markingPointKey == null)
                return;
            markingPointKey = null;
            markingOptions.ShowLine(null, null);
        }

        private OmsiMarkingPoint MarkingPointOf(string key)
        {
            return markingSet?.Points.Find(candidate => candidate.Key == key);
        }

        /// <summary>Selects a point of the junction: the panel shows it, Del deletes it and a click on an anchor draws a line from it.</summary>
        private void SelectMarkingPoint(string key)
        {
            var point = MarkingPointOf(key);
            var anchor = markingAnchors.FindIndex(candidate => candidate.Key == key);
            if (point == null || anchor < 0)
                return;
            markingSelected = -1;
            markingPiece = -1;
            markingArea = -1;
            markingArrow = -1;
            markingCorners.Clear();
            markingFrom = anchor;
            markingPointKey = key;
            markingOptions.ShowLine(null, null);
            markingOptions.ShowPoint(point);
            UpdateMarkingPreview();
            SetStatus(Loc.T("markings.status.point_selected", ("key", key)));
        }

        /// <summary>Where a free point set at a world point goes, or null where that is off the carriageway of the junction.</summary>
        private OmsiMarkingSnap SnapMarking(OmsiMapPoint world, bool free, OmsiMarkingSet set)
        {
            return SnapMarking(world, free, set, ReferenceEquals(set, markingSet) ? CurrentMarkingSnapTargets() : null);
        }

        /// <summary>As above, with the targets already worked out for the set (null works them out with the set where needed).</summary>
        private OmsiMarkingSnap SnapMarking(OmsiMapPoint world, bool free, OmsiMarkingSet set, OmsiMarkingSnapTargets targets)
        {
            if (markingFrame == null)
                return null;
            var local = WorldToObject(world);
            var metersPerPixel = mapCanvas != null && !mapCanvas.ThreeDimensional ? mapCanvas.MetersPerPixel : MarkingPickReach() / MarkingPickPixels;
            var tolerance = OmsiJunctionMarkings.SnapTolerance(metersPerPixel);
            var watch = Stopwatch.StartNew();
            var snap = targets != null
                ? OmsiJunctionMarkings.Snap(targets, local[0], local[1], free, tolerance)
                : OmsiJunctionMarkings.Snap(markingFrame, set, local[0], local[1], free, tolerance);
            watch.Stop();
            var milliseconds = watch.Elapsed.TotalMilliseconds;
            markingSnapCount++;
            markingSnapTotalMilliseconds += milliseconds;
            markingSnapMaxMilliseconds = Math.Max(markingSnapMaxMilliseconds, milliseconds);
            if (milliseconds > SlowSnapMilliseconds)
                Debug.Log("Marking snap: " + milliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms (slow)");
            return snap.Valid && OnMarkingCarriageway(snap) ? snap : null;
        }

        /// <summary>
        /// True for a snapped place on the carriageway of the junction or piece, as its frame says at the place itself
        /// (<see cref="IOmsiMarkingFrame.OnCarriageway"/>): the arms' bands and the asphalt round the corners, a snap reach beyond.
        /// </summary>
        private bool OnMarkingCarriageway(OmsiMarkingSnap snap)
        {
            if (snap.Arm < 0 || snap.Arm >= markingFrame.ArmCount)
                return false;
            return markingFrame.OnCarriageway(snap.X, snap.Y, OmsiJunctionMarkings.LargestSnapMeters);
        }

        /// <summary>What a snap says in words, such as "carriageway edge"; empty for a point snapped to nothing.</summary>
        private static string MarkingSnapKind(OmsiMarkingSnap snap)
        {
            return snap == null || snap.SnappedTo == null ? string.Empty : Loc.T("markings.snap." + snap.SnappedTo); // i18n:keys
        }

        /// <summary>Marks where a point would snap to on the map: a crosshair with a guide line along its arm, none for a point set freely.</summary>
        private void ShowMarkingSnapTarget(OmsiMarkingSnap snap)
        {
            if (mapCanvas == null)
                return;
            if (snap == null || snap.SnappedTo == null || snap.SnappedTo == "anchor" || snap.Arm < 0 ||
                snap.Arm >= (markingIsPiece ? markingFrame.ArmCount : markingLayout.Arms.Count))
            {
                mapCanvas.SetMarkingSnapTarget(null, 0.0, 0.0);
                return;
            }
            // The guide runs one metre along the arm's way out: its heading at a star, the frame's own course at a piece (a bend turns it);
            // on an edge beside the places (a kerb round a corner, the asphalt's edge) along that edge.
            double directionX, directionY;
            if (snap.SnappedTo == "edge" && snap.SnapPlace == null)
            {
                if (!markingFrame.NearestEdge(snap.X, snap.Y, MarkingEdgeGuideReach, out _, out _, out directionX, out directionY))
                {
                    mapCanvas.SetMarkingSnapTarget(null, 0.0, 0.0);
                    return;
                }
            }
            else if (markingIsPiece)
            {
                if (!markingFrame.Place(snap.Arm, snap.Along, snap.Across, out var fromX, out var fromY, out _) ||
                    !markingFrame.Place(snap.Arm, snap.Along + 1.0, snap.Across, out var toX, out var toY, out _))
                {
                    mapCanvas.SetMarkingSnapTarget(null, 0.0, 0.0);
                    return;
                }
                directionX = toX - fromX;
                directionY = toY - fromY;
            }
            else
            {
                var heading = markingLayout.Arms[snap.Arm].HeadingDegrees * Math.PI / 180.0;
                directionX = Math.Sin(heading);
                directionY = Math.Cos(heading);
            }
            var target = ObjectToWorld(markingTile, markingJunction, snap.X, snap.Y);
            var along = ObjectToWorld(markingTile, markingJunction, snap.X + directionX, snap.Y + directionY);
            mapCanvas.SetMarkingSnapTarget(target, along.X - target.X, along.Y - target.Y);
        }

        /// <summary>The key of the anchor at a place among the anchors, or null.</summary>
        private string MarkingAnchorKey(int anchor)
        {
            return anchor >= 0 && anchor < markingAnchors.Count ? markingAnchors[anchor].Key : null;
        }

        /// <summary>The keys of the anchors at some places among the anchors.</summary>
        private List<string> MarkingAnchorKeys(IEnumerable<int> anchors)
        {
            var keys = new List<string>();
            foreach (var anchor in anchors)
                keys.Add(markingAnchors[anchor].Key);
            return keys;
        }

        /// <summary>
        /// A click on free carriageway: sets a point where the snap says. A click that snapped onto an anchor or point takes that anchor
        /// instead and sets none. With a line begun the point ends it, with an area being outlined it is the next corner, else it is
        /// set and chosen as the start of a line. False where the click lies off the carriageway.
        /// </summary>
        private bool PlaceMarkingPoint(OmsiMapPoint world, bool free)
        {
            var snap = SnapMarking(world, free, markingSet);
            if (snap == null)
                return false;
            if (snap.AnchorKey != null)
            {
                var existing = markingAnchors.FindIndex(candidate => candidate.Key == snap.AnchorKey);
                if (existing >= 0)
                {
                    ClickMarkingAnchor(existing);
                    return true;
                }
            }
            var set = markingSet.Copy();
            var key = set.NextPointKey();
            set.Points.Add(new OmsiMarkingPoint { Key = key, Arm = snap.Arm, Along = snap.Along, Across = snap.Across, SnapPlace = snap.SnapPlace });
            Debug.Log("Marking point " + key + " at arm " + snap.Arm + ", " + snap.Along.ToString("0.###", CultureInfo.InvariantCulture) + " m along, " +
                      snap.Across.ToString("0.###", CultureInfo.InvariantCulture) + " m across, " + (snap.SnappedTo ?? "free") +
                      (snap.SnapPlace != null ? " (" + snap.SnapPlace + ")" : string.Empty));
            var done = Loc.T("markings.done.point_set", ("key", key));
            if (markingOptions.AreaFill.HasValue || markingCorners.Count > 0)
            {
                var corners = MarkingAnchorKeys(markingCorners);
                corners.Add(key);
                ApplyMarkingSet(set, done, cornerKeys: corners);
                return true;
            }
            if (markingFrom >= 0)
            {
                var line = new OmsiMarkingLine { From = markingAnchors[markingFrom].Key, To = key, Style = markingOptions.Style };
                set.Lines.Add(line);
                ApplyMarkingSet(set, Loc.T("markings.done.point_line", ("key", key), ("style", MarkingTexts.StyleInlineName(line.Style))));
                return true;
            }
            ApplyMarkingSet(set, done, selectPoint: key);
            return true;
        }

        private void StartMarkingPointDrag(int anchor)
        {
            markingDragKey = null;
            markingDragMoved = false;
            markingDragSnap = null;
            markingDragTargets = null;
            if (!CanEdit || markingSet == null || anchor < 0 || anchor >= markingAnchors.Count || !markingAnchors[anchor].IsFree)
                return;
            markingDragKey = markingAnchors[anchor].Key;
        }

        /// <summary>
        /// The point begins to move: it is the selected one and nothing else is. The preview rebuilds the anchors and pieces (a point's
        /// lines are split at the crossings they make), so no index of a piece, line, area or corner may outlive it.
        /// </summary>
        private void BeginMarkingPointMove()
        {
            var point = MarkingPointOf(markingDragKey);
            markingSelected = -1;
            markingPiece = -1;
            markingArea = -1;
            markingArrow = -1;
            markingCorners.Clear();
            markingPointKey = markingDragKey;
            if (point != null)
                markingOptions.ShowPoint(point);
        }

        /// <summary>The point follows the pointer in the vector layer only: the set with the point moved gives the anchors, lines and areas shown.</summary>
        private void DragMarkingPoint(double x, double y, bool free)
        {
            if (markingDragKey == null || markingSet == null)
                return;
            roadPointer = new OmsiMapPoint(x, y);
            if (!markingDragMoved)
                BeginMarkingPointMove();
            markingDragMoved = true;
            // Crossings come from lines between arm anchors only, so they are those of the set as it is, whichever point moves.
            var crossings = CurrentMarkingSnapTargets().Crossings;
            markingDragSnap = SnapMarking(roadPointer.Value, free, null, DragSnapTargets(markingDragKey));
            // A point is not dropped onto an anchor or another point: it stays where it was while the pointer is there.
            var onAnchor = markingDragSnap != null && markingDragSnap.AnchorKey != null;
            var preview = markingSet.Copy();
            var point = preview.Points.Find(candidate => candidate.Key == markingDragKey);
            if (point != null && markingDragSnap != null && !onAnchor)
            {
                point.Arm = markingDragSnap.Arm;
                point.Along = markingDragSnap.Along;
                point.Across = markingDragSnap.Across;
                point.SnapPlace = markingDragSnap.SnapPlace;
            }
            LoadMarkingAnchors(preview, false, crossings);
            markingDragProblem = markingDragSnap == null || onAnchor;
            markingDragPlan = markingDragSnap == null
                ? Loc.T("markings.status.point_not_there")
                : onAnchor ? Loc.T("markings.plan.point_on_anchor")
                : Loc.T("markings.plan.point_drag", ("snapped", markingDragSnap.SnappedTo != null ? "yes" : "no"), ("kind", MarkingSnapKind(markingDragSnap)));
            UpdateMarkingPreview();
        }

        // The latest pointer place of a drag, applied once per frame: a snap costs milliseconds at a junction with many lines.
        private bool markingDragQueued;
        private double markingQueuedX;
        private double markingQueuedY;
        private bool markingQueuedFree;
        private bool markingPreviewQueued;

        private void QueueMarkingPointDrag(double x, double y, bool free)
        {
            if (markingDragKey == null || mapCanvas == null)
                return;
            markingQueuedX = x;
            markingQueuedY = y;
            markingQueuedFree = free;
            if (markingDragQueued)
                return;
            markingDragQueued = true;
            mapCanvas.schedule.Execute(() =>
            {
                if (!markingDragQueued)
                    return;
                markingDragQueued = false;
                DragMarkingPoint(markingQueuedX, markingQueuedY, markingQueuedFree);
            });
        }

        /// <summary>The pointer moved over the markings tool: the plan is shown once per frame with the latest place, not at every event.</summary>
        private void QueueMarkingPreview()
        {
            if (markingPreviewQueued || mapCanvas == null)
                return;
            markingPreviewQueued = true;
            mapCanvas.schedule.Execute(() =>
            {
                markingPreviewQueued = false;
                if (!MarkingDragging)
                    UpdateMarkingPreview();
            });
        }

        private void DropMarkingPoint(double x, double y, bool free)
        {
            var key = markingDragKey;
            // A move still waiting for its frame counts: the point is dropped where the pointer let go.
            var moved = markingDragMoved || markingDragQueued;
            markingDragQueued = false;
            markingDragKey = null;
            markingDragMoved = false;
            markingDragSnap = null;
            if (key == null || !moved || markingSet == null)
            {
                markingDragTargets = null;
                RestoreMarkingAnchors();
                return;
            }
            var snap = SnapMarking(new OmsiMapPoint(x, y), free, null, DragSnapTargets(key));
            markingDragTargets = null;
            var set = markingSet.Copy();
            var point = set.Points.Find(candidate => candidate.Key == key);
            if (snap == null || point == null)
            {
                RestoreMarkingAnchors();
                SetStatusT("markings.status.point_not_there");
                return;
            }
            if (snap.AnchorKey != null)
            {
                // Dropped onto an anchor or another point: the point stays where it was.
                RestoreMarkingAnchors();
                SetStatusT("markings.status.point_on_anchor");
                return;
            }
            if (point.Arm == snap.Arm && Math.Abs(point.Along - snap.Along) < 0.0005 && Math.Abs(point.Across - snap.Across) < 0.0005 && point.SnapPlace == snap.SnapPlace)
            {
                RestoreMarkingAnchors();
                SelectMarkingPoint(key);
                return;
            }
            point.Arm = snap.Arm;
            point.Along = snap.Along;
            point.Across = snap.Across;
            point.SnapPlace = snap.SnapPlace;
            Debug.Log("Marking point " + key + " moved to arm " + snap.Arm + ", " + snap.Along.ToString("0.###", CultureInfo.InvariantCulture) + " m along, " +
                      snap.Across.ToString("0.###", CultureInfo.InvariantCulture) + " m across, " + (snap.SnappedTo ?? "free"));
            ApplyMarkingSet(set, Loc.T("markings.done.point_moved", ("key", key)), selectPoint: key);
            RestoreMarkingAnchors();
        }

        private void CancelMarkingPointDrag()
        {
            markingDragQueued = false;
            var moved = MarkingDragging;
            markingDragKey = null;
            markingDragMoved = false;
            markingDragSnap = null;
            markingDragTargets = null;
            if (!moved)
                return;
            RestoreMarkingAnchors();
            SetStatusT("markings.status.point_drag_cancelled");
        }

        /// <summary>Shows the anchors as the junction holds them, after a point was dragged and let go or not.</summary>
        private void RestoreMarkingAnchors()
        {
            if (markingFrame != null && markingSet != null)
                LoadMarkingAnchors(markingSet);
            UpdateMarkingPreview();
        }

        /// <summary>Takes the selected point out with the lines and areas drawn from or to it, as one undo step.</summary>
        private void DeleteSelectedMarkingPoint()
        {
            var key = markingPointKey;
            if (key == null || markingSet == null || MarkingPointOf(key) == null)
                return;
            var set = markingSet.Copy();
            var removal = set.RemovePoint(key);
            ApplyMarkingSet(set, Loc.T("markings.done.point_deleted", ("key", key), ("lines", removal.Lines), ("areas", removal.Areas)));
        }

        /// <summary>
        /// Logs what snapping cost so far: the number of snaps, their mean and their longest time in milliseconds; the figures for the
        /// check that one click or move stays cheap.
        /// </summary>
        private void RecordMarkingPreviewCost(double milliseconds)
        {
            markingPreviewCount++;
            markingPreviewTotalMilliseconds += milliseconds;
            markingPreviewMaxMilliseconds = Math.Max(markingPreviewMaxMilliseconds, milliseconds);
            if (milliseconds > SlowSnapMilliseconds)
                Debug.Log("Marking preview: " + milliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms (slow)");
        }

        private void LogMarkingSnapCost(string where)
        {
            if (markingPreviewCount > 0)
                Debug.Log("Marking preview cost (" + where + "): " + markingPreviewCount + " updates, mean " +
                          (markingPreviewTotalMilliseconds / markingPreviewCount).ToString("0.000", CultureInfo.InvariantCulture) + " ms, max " +
                          markingPreviewMaxMilliseconds.ToString("0.000", CultureInfo.InvariantCulture) + " ms");
            if (markingSnapCount == 0)
                return;
            Debug.Log("Marking snap cost (" + where + "): " + markingSnapCount + " snaps, mean " +
                      (markingSnapTotalMilliseconds / markingSnapCount).ToString("0.000", CultureInfo.InvariantCulture) + " ms, max " +
                      markingSnapMaxMilliseconds.ToString("0.000", CultureInfo.InvariantCulture) + " ms");
        }

        /// <summary>
        /// For command-line checks: <c>-markingClick weltX weltY [shift]</c> clicks the markings tool at a world point as the mouse
        /// does (snapping, placing, selecting), <c>-markingDrag pN weltX weltY [shift]</c> drags that point to a world point and lets go,
        /// <c>-markingDrag pN weltX weltY [shift] cancel</c> drags and cancels, <c>hold</c> leaves it dragged for the screenshot, <c>-markingHover weltX weltY [shift]</c> moves the pointer there (crosshair and plan), <c>-markingUndo [n]</c> undoes n steps. The result goes to the log as "Marking click:" and
        /// "Marking drag:", the snap as the click saw it as "Marking snap:".
        /// </summary>
        private void RunMarkingClickArguments(string[] args)
        {
            // Each one in the order given, so a click can set a point and a drag move it.
            for (var at = 0; at < args.Length; at++)
            {
                if (args[at] == "-markingClick")
                    RunMarkingClick(ArgumentWords(args, at));
                else if (args[at] == "-markingDrag")
                    RunMarkingDrag(ArgumentWords(args, at));
                else if (args[at] == "-markingHover")
                    RunMarkingHover(ArgumentWords(args, at));
                else if (args[at] == "-markingUndo" || args[at] == "-markingRedo")
                {
                    // In the order given, so a drag can be taken back and put back again in one run.
                    var redo = args[at] == "-markingRedo";
                    var words = ArgumentWords(args, at);
                    for (var steps = words.Count > 0 && int.TryParse(words[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 1; steps > 0; steps--)
                    {
                        if (redo)
                            StepHistory(redoSteps, undoSteps, false);
                        else
                            StepHistory(undoSteps, redoSteps, true);
                        Debug.Log((redo ? "Marking redo: " : "Marking undo: ") + statusLabel?.text);
                    }
                    RefreshMarkingTarget();
                    UpdateMarkingPreview();
                }
            }
        }

        private void RunMarkingHover(List<string> words)
        {
            if (words.Count < 2 || !TryNumber(words[0], out var x) || !TryNumber(words[1], out var y))
            {
                Debug.LogWarning("-markingHover needs two numbers, the world east and north in metres, and optionally shift; nothing is shown.");
                return;
            }
            SetTool(EditorTool.Markings);
            markingForcedShift = words.Contains("shift");
            roadPointer = new OmsiMapPoint(x, y);
            // Repeated, so the log shows a mean over many moves as the mouse makes them.
            var repeat = 1;
            if (words.Contains("repeat") && words.IndexOf("repeat") + 1 < words.Count && int.TryParse(words[words.IndexOf("repeat") + 1], out var times))
                repeat = Math.Max(1, times);
            for (var move = 0; move < repeat; move++)
                UpdateMarkingPreview();
            Debug.Log("Marking hover: " + (markingOptions?.PlanText ?? string.Empty));
            if (repeat > 1)
                LogMarkingSnapCost("hover");
        }

        private void RunMarkingClick(List<string> words)
        {
            if (words.Count < 2 || !TryNumber(words[0], out var x) || !TryNumber(words[1], out var y))
            {
                Debug.LogWarning("-markingClick needs two numbers, the world east and north in metres, and optionally shift; nothing is clicked.");
                return;
            }
            var shift = words.Contains("shift");
            SetTool(EditorTool.Markings);
            var world = new OmsiMapPoint(x, y);
            if (words.Contains("breakdown") && markingFrame != null)
                LogMarkingCostBreakdown(world, shift);
            var preview = markingFrame != null ? SnapMarking(world, shift, markingSet) : null;
            Debug.Log("Marking snap: " + (preview == null ? "none (off the carriageway)"
                : "arm " + preview.Arm + ", along " + preview.Along.ToString("0.###", CultureInfo.InvariantCulture) + ", across " +
                  preview.Across.ToString("0.###", CultureInfo.InvariantCulture) + ", to " + (preview.SnappedTo ?? "nothing") +
                  ", place " + (preview.SnapPlace ?? "-") + ", anchor " + (preview.AnchorKey ?? "-") + ", height " +
                  preview.Height.ToString("0.###", CultureInfo.InvariantCulture)));
            markingForcedShift = shift;
            roadPointer = world;
            roadClickShift = shift;
            ClickMarking(x, y);
            markingForcedShift = null;
            Debug.Log("Marking click: " + statusLabel?.text);
            LogMarkingSnapCost("click");
        }

        /// <summary>For <c>-markingClick x y breakdown</c>: the mean time of the parts of one pointer move over 20 runs, warm.</summary>
        private void LogMarkingCostBreakdown(OmsiMapPoint world, bool free)
        {
            const int runs = 20;
            var local = WorldToObject(world);
            var tolerance = OmsiJunctionMarkings.SnapTolerance(mapCanvas != null ? mapCanvas.MetersPerPixel : 0.25);
            double Mean(Action action)
            {
                action();
                var watch = Stopwatch.StartNew();
                for (var run = 0; run < runs; run++)
                    action();
                return watch.Elapsed.TotalMilliseconds / runs;
            }
            var anchors = Mean(() => OmsiJunctionMarkings.AllAnchors(markingFrame, markingSet));
            var pieces = Mean(() => OmsiJunctionMarkings.Pieces(markingFrame, markingAnchors, markingSet.Lines));
            var snap = Mean(() => OmsiJunctionMarkings.Snap(markingFrame, markingSet, local[0], local[1], free, tolerance));
            var copy = Mean(() => markingSet.Copy());
            var targets = OmsiJunctionMarkings.SnapTargets(markingFrame, markingSet);
            var targetsCost = Mean(() => OmsiJunctionMarkings.SnapTargets(markingFrame, markingSet));
            var snapTargets = Mean(() => OmsiJunctionMarkings.Snap(targets, local[0], local[1], free, tolerance));
            var anchorsCached = Mean(() => OmsiJunctionMarkings.AllAnchors(markingFrame, markingSet, targets.Crossings));
            Debug.Log("Marking cost breakdown (" + markingSet.Lines.Count + " lines, " + markingAnchors.Count + " anchors, " + markingPieces.Count + " pieces): AllAnchors " +
                      anchors.ToString("0.00", CultureInfo.InvariantCulture) + " ms, Pieces " + pieces.ToString("0.00", CultureInfo.InvariantCulture) + " ms, Snap " +
                      snap.ToString("0.00", CultureInfo.InvariantCulture) + " ms, Copy " + copy.ToString("0.00", CultureInfo.InvariantCulture) + " ms, SnapTargets (once) " +
                      targetsCost.ToString("0.00", CultureInfo.InvariantCulture) + " ms, Snap (targets) " + snapTargets.ToString("0.000", CultureInfo.InvariantCulture) +
                      " ms, AllAnchors (cached crossings) " + anchorsCached.ToString("0.00", CultureInfo.InvariantCulture) + " ms");
        }

        private void RunMarkingDrag(List<string> words)
        {
            if (words.Count < 3 || !OmsiMarkingPoint.IsPointKey(words[0]) || !TryNumber(words[1], out var x) || !TryNumber(words[2], out var y))
            {
                Debug.LogWarning("-markingDrag needs a point key and two numbers, such as p0 120.5 80, and optionally shift and cancel; nothing is dragged.");
                return;
            }
            var shift = words.Contains("shift");
            SetTool(EditorTool.Markings);
            var anchor = markingAnchors.FindIndex(candidate => candidate.Key == words[0]);
            if (anchor < 0)
            {
                Debug.LogWarning("-markingDrag: the junction has no point " + words[0] + " on an arm it still has; nothing is dragged.");
                return;
            }
            StartMarkingPointDrag(anchor);
            // The first move reads the set anew; the mean of the same move repeated is what each further pointer move costs.
            DragMarkingPoint(x, y, shift);
            if (words.Contains("repeat"))
            {
                const int runs = 10;
                var watch = Stopwatch.StartNew();
                for (var run = 0; run < runs; run++)
                    DragMarkingPoint(x, y, shift);
                Debug.Log("Marking drag move: mean " + (watch.Elapsed.TotalMilliseconds / runs).ToString("0.0", CultureInfo.InvariantCulture) + " ms over " + runs + " moves");
            }
            Debug.Log("Marking drag: preview " + markingDragPlan + (markingDragSnap != null ? " (to " + (markingDragSnap.SnappedTo ?? "nothing") + ")" : string.Empty));
            if (words.Contains("hold"))
                return;
            if (words.Contains("cancel"))
                CancelMarkingPointDrag();
            else
                DropMarkingPoint(x, y, shift);
            Debug.Log("Marking drag: " + statusLabel?.text);
            LogMarkingSnapCost("drag");
        }

        /// <summary>The arguments after a name up to the next one that starts with a minus and is no number.</summary>
        private static List<string> ArgumentWords(string[] args, int at)
        {
            var words = new List<string>();
            for (var index = at + 1; index < args.Length; index++)
            {
                if (args[index].StartsWith("-", StringComparison.Ordinal) && !TryNumber(args[index], out _))
                    break;
                words.Add(args[index]);
            }
            return words;
        }

        private static bool TryNumber(string word, out double value)
        {
            return double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
