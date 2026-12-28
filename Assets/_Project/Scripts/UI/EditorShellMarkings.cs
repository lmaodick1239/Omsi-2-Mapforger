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
    /// The markings tool (ADR 044), modelled on Town Road Lane: on a junction made in this project it shows the anchors of
    /// its arms; a click on one and then another draws a line between them in the chosen style, a click on a line selects
    /// it for another style, another curvature or deleting. Every change makes the junction again with its markings and
    /// puts it in place of the old one, as one undo step.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        /// <summary>An anchor or line counts as under the pointer within this many pixels.</summary>
        private const float MarkingPickPixels = 10f;

        private MarkingToolOptions markingOptions;

        // The junction whose markings are edited and what was read of it: its anchors in the object frame and in world
        // metres with their heights; the anchor a new line starts from, the one under the pointer and the selected line,
        // each -1 for none.
        private OmsiTileSummary markingTile;
        private OmsiObjectRecord markingJunction;
        private OmsiGeneratedJunction markingMade;
        private OmsiJunctionLayout markingLayout;

        // A road piece with one mouth (ADR 106) is marked through the same anchors, lines, areas, arrows and points, from its own marking frame:
        // markingMade and markingLayout stay empty then. The piece as stored and as built (for its frame) are kept while it is the target, and
        // the asset path both were read from, so a changed file (an undo, a rebuild) is read anew.
        private bool markingIsPiece;

        // Where the time of the last edit at a road piece went, in ms, for the log: building the piece, putting it in place in the session, and
        // the undo step with the refresh of the views.
        private double markingPlanMilliseconds;
        private double markingSessionMilliseconds;
        private double markingPushMilliseconds;
        // Reading the piece's definition again after it was made anew, and what writing its folder took.
        private double markingDefinitionMilliseconds;
        private OmsiGeneratedObjectWrite markingWritten;
        // What the shell last spent fitting the terrain again in RefreshAfterChange (ADR 022), for the same log line.
        private double lastTerrainRefitMilliseconds;

        // The choices of Auto at a piece the command line gave (-markingGiveWay, -markingRed, -markingCutEdge); null leaves what the panel holds.
        private OmsiGiveWayMarking? markingAutoGiveWay;
        private bool? markingAutoRed;
        private bool? markingAutoCut;

        [Serializable]
        private sealed class MarkingAutoChoices
        {
            public string giveWay;
            public bool redCycleCrossing;
            public bool cutEdgeLine;

            public MarkingAutoChoices(OmsiPieceMarkingOptions options)
            {
                giveWay = options.GiveWay.ToString();
                redCycleCrossing = options.RedCycleCrossing;
                cutEdgeLine = options.CutEdgeLine == true;
            }
        }
        private OmsiRoadPieceDefinition markingPieceDefinition;
        private OmsiRoadPieceModel markingPieceModel;
        private string markingTargetAsset;
        private List<OmsiMarkingAnchor> markingAnchors = new List<OmsiMarkingAnchor>();
        private readonly List<OmsiMapPoint> markingAnchorPoints = new List<OmsiMapPoint>();
        private readonly List<double> markingAnchorHeights = new List<double>();
        private List<OmsiMarkingPiece> markingPieces = new List<OmsiMarkingPiece>();
        private int markingFrom = -1;
        private int markingHover = -1;
        private int markingSelected = -1;

        // The piece of the selected line under the pointer when it was clicked, by its place in markingPieces; -1 for none.
        private int markingPiece = -1;

        // The anchors round the area being outlined, by their place in markingAnchors, and the selected area, -1 for none.
        private readonly List<int> markingCorners = new List<int>();
        private int markingArea = -1;

        // The selected arrow, -1 for none.
        private int markingArrow = -1;

        private void CreateMarkingOptions()
        {
            markingOptions = new MarkingToolOptions();
            markingOptions.style.display = DisplayStyle.None;
            markingOptions.StyleChosen += style =>
            {
                // A line style ends outlining an area and lets go of a selected point, area or arrow.
                markingCorners.Clear();
                ReleaseMarkingPoint();
                if (markingArea >= 0 || markingArrow >= 0)
                {
                    markingArea = -1;
                    markingArrow = -1;
                    markingOptions.ShowLine(null, null);
                }
                if (markingSelected < 0 || markingSet == null)
                {
                    UpdateMarkingPreview();
                    return;
                }
                var name = MarkingTexts.StyleInlineName(style);
                if (markingOptions.PieceScope && markingPiece >= 0)
                {
                    var piece = markingPieces[markingPiece];
                    if (piece.Style == style)
                        return;
                    var lines = CopyMarkings();
                    ChangePiece(lines[piece.Line], piece, setting => setting.Style = style == lines[piece.Line].Style ? (OmsiMarkingStyle?)null : style);
                    ApplyMarkings(lines, CopyAreas(), markingSelected, Loc.T("markings.done.piece_changed", ("style", name)));
                }
                else if (markingSet.Lines[markingSelected].Style != style)
                {
                    var lines = CopyMarkings();
                    lines[markingSelected].Style = style;
                    ApplyMarkings(lines, CopyAreas(), markingSelected, Loc.T("markings.done.line_changed", ("style", name)));
                }
            };
            markingOptions.FillChosen += fill =>
            {
                // A fill starts outlining an area; with an area selected it changes that area.
                markingFrom = -1;
                ReleaseMarkingPoint();
                markingArrow = -1;
                if (markingSelected >= 0)
                {
                    markingSelected = -1;
                    markingPiece = -1;
                    markingOptions.ShowLine(null, null);
                }
                if (markingArea < 0 || markingSet == null)
                {
                    UpdateMarkingPreview();
                    SetStatusT("markings.status.area_start");
                    return;
                }
                if (markingSet.Areas[markingArea].Fill == fill)
                    return;
                var areas = CopyAreas();
                areas[markingArea].Fill = fill;
                ApplyMarkings(CopyMarkings(), areas, -1, Loc.T("markings.done.area_changed", ("fill", MarkingTexts.FillInlineName(fill))), markingArea);
            };
            markingOptions.AngleCommitted += () =>
            {
                if (markingArea < 0 || markingSet == null || Math.Abs(markingSet.Areas[markingArea].Angle - markingOptions.Angle) < 0.05)
                    return;
                var areas = CopyAreas();
                areas[markingArea].Angle = markingOptions.Angle;
                ApplyMarkings(CopyMarkings(), areas, -1, Loc.T("markings.done.angle"), markingArea);
            };
            markingOptions.ArrowChosen += kind =>
            {
                // An arrow kind lays arrows on clicked lanes; with an arrow selected it changes that arrow.
                markingFrom = -1;
                ReleaseMarkingPoint();
                markingCorners.Clear();
                markingArea = -1;
                if (markingSelected >= 0)
                {
                    markingSelected = -1;
                    markingPiece = -1;
                    markingOptions.ShowLine(null, null);
                }
                if (markingArrow < 0 || markingSet == null)
                {
                    UpdateMarkingPreview();
                    SetStatus(Loc.T("markings.status.arrow_start", ("arrow", MarkingTexts.ArrowInlineName(kind))));
                    return;
                }
                if (markingSet.Arrows[markingArrow].Kind == kind)
                    return;
                var arrows = CopyArrows();
                arrows[markingArrow].Kind = kind;
                ApplyMarkings(CopyMarkings(), CopyAreas(), arrows, -1, Loc.T("markings.done.arrow_changed", ("arrow", MarkingTexts.ArrowInlineName(kind))), -1, markingArrow);
            };
            markingOptions.DistanceCommitted += () =>
            {
                if (markingArrow < 0 || markingSet == null || Math.Abs(markingSet.Arrows[markingArrow].Distance - markingOptions.Distance) < 0.005)
                    return;
                var arrows = CopyArrows();
                arrows[markingArrow].Distance = markingOptions.Distance;
                ApplyMarkings(CopyMarkings(), CopyAreas(), arrows, -1, Loc.T("markings.done.arrow_moved"), -1, markingArrow);
            };
            markingOptions.PieceVisibilityToggled += () =>
            {
                if (markingPiece < 0 || markingSet == null)
                    return;
                var piece = markingPieces[markingPiece];
                var lines = CopyMarkings();
                ChangePiece(lines[piece.Line], piece, setting => setting.Hidden = !piece.Hidden);
                ApplyMarkings(lines, CopyAreas(), markingSelected, Loc.T(piece.Hidden ? "markings.done.piece_shown" : "markings.done.piece_hidden")); // i18n:keys
            };
            markingOptions.AutoRequested += SuggestMarkings;
            markingOptions.CurvatureCommitted += () =>
            {
                if (markingSelected < 0 || markingSet == null || markingSet.Lines[markingSelected].Curvature == markingOptions.Curvature)
                    return;
                var lines = CopyMarkings();
                lines[markingSelected].Curvature = markingOptions.Curvature;
                ApplyMarkings(lines, CopyAreas(), markingSelected, Loc.T("markings.done.curvature"));
            };
            markingOptions.DeleteRequested += DeleteSelectedMarking;
            markingOptions.CloseRequested += () => SetTool(EditorTool.Drag);
            markingOptions.HintChanged += (text, warning) => ShowToolHint(markingOptions, text, warning);
            objectsPanelHost.Add(markingOptions);
        }

        private void BeginMarkingTool()
        {
            if (markingOptions == null || mapCanvas == null || currentSummary == null)
                return;
            objectsPanel.style.display = DisplayStyle.None;
            if (roadPanel != null)
                roadPanel.style.display = DisplayStyle.None;
            if (terrainOptions != null)
                terrainOptions.style.display = DisplayStyle.None;
            markingOptions.style.display = DisplayStyle.Flex;
            objectsPanelHost.style.display = DisplayStyle.Flex;
            mapCanvas.ShowSplineEnds = false;
            mapCanvas.BeginRoad();
            ClearMarkingTarget();
            var item = selection.Count == 1 ? selection[0] : null;
            if (item?.Tile == null || !TargetMarkingJunction(item.Tile, item.Record))
            {
                // A road piece that cannot be marked has said why.
                if (item?.Tile == null || !IsRoadPiece(item.Record))
                    SetStatusT("markings.status.start");
            }
            else
                KeepMarkingJunctionClear();
        }

        /// <summary>Keeps the junction being marked clear of the markings window (ADR 098, M4); only when it was chosen, not on a refresh or undo.</summary>
        private void KeepMarkingJunctionClear()
        {
            KeepClearOfToolWindow(markingOptions, () => activeTool == EditorTool.Markings, () => ObjectWorldPoint(markingTile, markingJunction));
        }

        private void EndMarkingTool()
        {
            mapCanvas?.EndRoad();
            if (mapCanvas != null)
            {
                mapCanvas.ShowSplineEnds = true;
                mapCanvas.ClearRoadPreview();
            }
            if (markingOptions != null)
                markingOptions.style.display = DisplayStyle.None;
            if (objectsPanelHost != null && !objectsPanelOpen)
                objectsPanelHost.style.display = DisplayStyle.None;
            ClearMarkingTarget();
        }

        private void ClearMarkingTarget()
        {
            markingTile = null;
            markingJunction = null;
            markingMade = null;
            markingLayout = null;
            markingIsPiece = false;
            markingPieceDefinition = null;
            markingPieceModel = null;
            markingTargetAsset = null;
            markingFrame = null;
            markingSet = null;
            ReleaseMarkingSnapTargets();
            markingPointKey = null;
            markingDragKey = null;
            markingDragMoved = false;
            markingAnchors = new List<OmsiMarkingAnchor>();
            markingAnchorPoints.Clear();
            markingAnchorHeights.Clear();
            markingAnchorKinds.Clear();
            markingPieces = new List<OmsiMarkingPiece>();
            markingFrom = -1;
            markingHover = -1;
            markingSelected = -1;
            markingPiece = -1;
            markingCorners.Clear();
            markingArea = -1;
            markingArrow = -1;
            markingOptions?.ShowLine(null, null);
            markingOptions?.ShowPieceAuto(false, null, false);
            markingOptions?.ShowJunction(Loc.T("markings.click_junction"));
            markingOptions?.ShowPlan(string.Empty, false);
        }

        /// <summary>
        /// Edits the markings of a junction the editor made: reads its arms as they would be made again and lays out their
        /// anchors. A road piece with one mouth is marked the same way, from its own frame. False with the reason shown when it is
        /// no such object.
        /// </summary>
        private bool TargetMarkingJunction(OmsiTileSummary tile, OmsiObjectRecord record)
        {
            if (IsRoadPiece(record))
                return TargetMarkingPiece(tile, record, null);
            var made = MadeJunction(record.AssetPath);
            if (made == null)
                return false;
            var rebuild = OmsiJunctionRebuild.Prepare(currentSummary, Junctions(), made, tile, record);
            if (rebuild == null)
            {
                SetStatusT("lanes.status.mismatch", ("id", record.Id));
                return false;
            }
            OmsiJunctionLayout layout;
            try
            {
                layout = OmsiJunctionLayout.Build(rebuild.PlanTurn(0, made.Arms[0].HeadingDegrees, PlainRoadTexture()).Arms, PlainRoadTexture());
            }
            catch (ArgumentException exception)
            {
                SetStatusT("lanes.status.layout_failed", ("id", record.Id), ("reason", exception.Message));
                return false;
            }
            var keep = new MarkingKept(this, record);
            markingIsPiece = false;
            markingPieceDefinition = null;
            markingPieceModel = null;
            markingMade = made;
            markingLayout = layout;
            EnterMarkingTarget(tile, record, new OmsiJunctionMarkingFrame(layout), made.MarkingSet(), keep);
            markingOptions.ShowPieceAuto(false, null, false);
            markingOptions.ShowJunction(Loc.T("markings.junction", ("id", record.Id), ("arms", made.Arms.Count), ("lines", markingSet.Lines.Count), ("areas", markingSet.Areas.Count),
                ("arrows", markingSet.Arrows.Count)));
            FinishMarkingTarget(record, "markings.status.target");
            return true;
        }

        /// <summary>What stays selected when the same object is targeted again after a change: the line, area and arrow by their place.</summary>
        private readonly struct MarkingKept
        {
            public readonly int Line;
            public readonly int Area;
            public readonly int Arrow;

            public MarkingKept(EditorShellBootstrap shell, OmsiObjectRecord record)
            {
                var same = ReferenceEquals(record, shell.markingJunction);
                Line = same ? shell.markingSelected : -1;
                Area = same ? shell.markingArea : -1;
                Arrow = same ? shell.markingArrow : -1;
            }
        }

        /// <summary>Takes a target's frame and markings as the ones worked on and lays out its anchors; what was selected stays where it still is.</summary>
        private void EnterMarkingTarget(OmsiTileSummary tile, OmsiObjectRecord record, IOmsiMarkingFrame frame, OmsiMarkingSet set, MarkingKept keep)
        {
            markingTile = tile;
            markingJunction = record;
            markingTargetAsset = record.AssetPath;
            markingFrame = frame;
            markingSet = set;
            ReleaseMarkingSnapTargets();
            markingPiece = -1;
            LoadMarkingAnchors(markingSet);
            markingPointKey = null;
            markingDragKey = null;
            markingDragMoved = false;
            markingFrom = -1;
            // Anchors are counted anew, so an outline begun is let go.
            markingCorners.Clear();
            markingSelected = keep.Line >= 0 && keep.Line < markingSet.Lines.Count ? keep.Line : -1;
            markingArea = keep.Area >= 0 && keep.Area < markingSet.Areas.Count ? keep.Area : -1;
            markingArrow = keep.Arrow >= 0 && keep.Arrow < markingSet.Arrows.Count ? keep.Arrow : -1;
            markingOptions.ShowLine(markingSelected >= 0 ? markingSet.Lines[markingSelected] : null, null, markingSelected < 0 || MarkingCurvatureApplies(markingSet.Lines[markingSelected]));
            if (markingArea >= 0)
                markingOptions.ShowArea(markingSet.Areas[markingArea]);
            if (markingArrow >= 0)
                markingOptions.ShowArrow(markingSet.Arrows[markingArrow]);
        }

        private void FinishMarkingTarget(OmsiObjectRecord record, string statusKey)
        {
            if (selection.Count != 1 || !ReferenceEquals(selection[0].Record, record))
            {
                selection.Clear();
                selection.Add(new MapSelectionItem { Tile = markingTile, Record = record });
                ApplySelection(markingTile);
            }
            UpdateMarkingPreview();
            SetStatusT(statusKey, ("id", record.Id)); // i18n:keys
        }

        /// <summary>
        /// Marks a road piece with one mouth: its anchors, surface and lanes come from the piece as built from its stored definition
        /// (<paramref name="built"/> when the piece was just built again from it). The switches of Auto take what the piece holds only with
        /// <paramref name="presetAuto"/>, as at another piece or after Auto; after a hand edit the user's choice stays. False with the reason
        /// shown when it cannot be built.
        /// </summary>
        private bool TargetMarkingPiece(OmsiTileSummary tile, OmsiObjectRecord record, OmsiRoadPieceModel built, bool presetAuto = true)
        {
            var definition = PieceDefinition(record.AssetPath);
            if (definition == null)
                return false;
            var model = built ?? OmsiRoadPieceEditing.MarkingModel(definition, ReadInstalledFile);
            string reason = null;
            if (definition.IsReadOnly)
                reason = Loc.T("roadpiece.problem.readonly");
            else if (definition.Mouths.Count == 0)
                reason = Loc.T("roadpiece.problem.no_mouth");
            else if (model == null)
                reason = Loc.T("roadpiece.profile_missing", ("path", ReadInstalledFile(definition.ProfilePath) == null ? definition.ProfilePath : definition.Mouths[0].ProfilePath));
            else if (!model.IsBuilt)
                reason = Loc.T("roadpiece.problem.cannot_lay_out", ("detail", string.Join(" ", model.Errors)));
            var frame = reason == null ? OmsiRoadPieceMarkingFrame.Shared(model) : null;
            if (frame == null)
            {
                SetStatusT("markings.status.piece_cannot", ("id", record.Id), ("reason", reason ?? Loc.T("roadpiece.problem.cannot_lay_out", ("detail", string.Empty))));
                return false;
            }
            // The piece may lie in a tile that shows it from beside (a neighbouring tile's view); the file that holds it is the one to change.
            var holding = TileHolding(new MapSelectionItem { Tile = tile, Record = record }) ?? tile;
            var keep = new MarkingKept(this, record);
            markingIsPiece = true;
            markingPieceDefinition = definition;
            markingPieceModel = model;
            markingMade = null;
            markingLayout = null;
            EnterMarkingTarget(holding, record, frame, definition.Markings.Copy(), keep);
            markingOptions.ShowPieceAuto(true, presetAuto ? OmsiRoadPieceMarkings.DefaultOptions(model, markingSet, markingOptions.PieceAutoOptions.GiveWay) : null,
                OmsiRoadPieceMarkings.HasProfileEdgeLine(model));
            markingOptions.ShowJunction(Loc.T("markings.piece", ("id", record.Id), ("lines", markingSet.Lines.Count), ("areas", markingSet.Areas.Count),
                ("arrows", markingSet.Arrows.Count), ("points", markingSet.Points.Count)));
            FinishMarkingTarget(record, "markings.status.piece_target");
            foreach (var finding in model.MarkingFindings)
                Debug.Log("Marking finding (piece #" + record.Id + "): " + finding);
            return true;
        }

        /// <summary>
        /// Whether a line's curvature bends it: between two anchors of different arms, as at a star junction; not along the main road of a
        /// road piece, where a line between the main arms follows the road, nor across one arm or from a crossing or a point.
        /// </summary>
        private bool MarkingCurvatureApplies(OmsiMarkingLine line)
        {
            if (!markingIsPiece)
                return true;
            var from = markingAnchors.Find(candidate => candidate.Key == line.From);
            var to = markingAnchors.Find(candidate => candidate.Key == line.To);
            if (from == null || to == null || from.IsCrossing || to.IsCrossing || from.IsFree || to.IsFree || from.Arm == to.Arm)
                return false;
            return from.Arm == 2 || to.Arm == 2;
        }

        /// <summary>An area's outline in world metres, closed, or null when its corners are gone.</summary>
        private OmsiMapPoint[] AreaPolygon(OmsiMarkingArea area)
        {
            var outline = OmsiJunctionMarkings.Outline(markingFrame, markingAnchors, markingSet.Lines, area);
            if (outline == null)
                return null;
            var points = new OmsiMapPoint[outline.Count + 1];
            for (var index = 0; index < outline.Count; index++)
                points[index] = ObjectToWorld(markingTile, markingJunction, outline[index][0], outline[index][1]);
            points[outline.Count] = points[0];
            return points;
        }

        /// <summary>The area of the junction a point lies in, the last drawn where several overlap, or -1.</summary>
        private int MarkingAreaAt(OmsiMapPoint point)
        {
            if (markingSet == null)
                return -1;
            for (var area = markingSet.Areas.Count - 1; area >= 0; area--)
            {
                var polygon = AreaPolygon(markingSet.Areas[area]);
                if (polygon == null)
                    continue;
                var inside = false;
                for (int index = 0, previous = polygon.Length - 1; index < polygon.Length; previous = index++)
                    if (polygon[index].Y > point.Y != polygon[previous].Y > point.Y &&
                        point.X < (polygon[previous].X - polygon[index].X) * (point.Y - polygon[index].Y) / (polygon[previous].Y - polygon[index].Y) + polygon[index].X)
                        inside = !inside;
                if (inside)
                    return area;
            }
            return -1;
        }

        /// <summary>
        /// A click on an anchor while outlining an area: adds it as the next corner, takes the last corner back when clicked
        /// again, or closes the area on the first corner and marks it, as one undo step.
        /// </summary>
        private void ClickAreaCorner(int anchor)
        {
            var fill = markingOptions.AreaFill ?? OmsiMarkingFill.Hatched;
            if (markingCorners.Count >= 3 && anchor == markingCorners[0])
            {
                var area = new OmsiMarkingArea { Fill = fill, Angle = markingOptions.Angle };
                foreach (var corner in markingCorners)
                    area.Corners.Add(markingAnchors[corner].Key);
                markingCorners.Clear();
                var areas = CopyAreas();
                areas.Add(area);
                ApplyMarkings(CopyMarkings(), areas, -1, Loc.T("markings.done.area_marked", ("fill", MarkingTexts.FillInlineName(fill))));
                return;
            }
            if (markingCorners.Count > 0 && anchor == markingCorners[markingCorners.Count - 1])
            {
                markingCorners.RemoveAt(markingCorners.Count - 1);
                SetStatusT("markings.done.corner_back");
            }
            else if (markingCorners.Contains(anchor))
                SetStatusT(anchor == markingCorners[0] ? "markings.status.three" : "markings.status.corner_used"); // i18n:keys
            else
            {
                markingCorners.Add(anchor);
                SetStatusT(markingCorners.Count >= 3 ? "markings.status.corner_close" : "markings.status.corner_more", ("n", markingCorners.Count)); // i18n:keys
            }
            UpdateMarkingPreview();
        }

        private List<OmsiMarkingArea> CopyAreas()
        {
            var areas = new List<OmsiMarkingArea>();
            foreach (var area in markingSet.Areas)
                areas.Add(area.Copy());
            return areas;
        }

        private List<OmsiMarkingArrow> CopyArrows()
        {
            var arrows = new List<OmsiMarkingArrow>();
            foreach (var arrow in markingSet.Arrows)
                arrows.Add(arrow.Copy());
            return arrows;
        }

        /// <summary>A point in world metres in the frame of the marked junction (x right, y forward), as ObjectToWorld undoes.</summary>
        private double[] WorldToObject(OmsiMapPoint point)
        {
            var centre = OmsiMapGeometry.TileLocalToWorld(markingTile.X, markingTile.Y, markingJunction.LocalX, markingJunction.LocalY, currentSummary.TileSizeMeters);
            var heading = markingJunction.HeadingDegrees * Math.PI / 180.0;
            var dx = point.X - centre.X;
            var dy = point.Y - centre.Y;
            return new[] { dx * Math.Cos(heading) - dy * Math.Sin(heading), dx * Math.Sin(heading) + dy * Math.Cos(heading) };
        }

        /// <summary>An arrow as lines in world metres, its shafts and heads; null when it cannot lie.</summary>
        private List<OmsiMapPoint[]> ArrowLines(OmsiMarkingArrow arrow)
        {
            var outlines = OmsiJunctionMarkings.ArrowOutlines(markingAnchors, arrow);
            if (outlines == null)
                return null;
            var lines = new List<OmsiMapPoint[]>();
            foreach (var outline in outlines)
                lines.Add(outline.ConvertAll(point => ObjectToWorld(markingTile, markingJunction, point[0], point[1])).ToArray());
            return lines;
        }

        /// <summary>The arrow of the junction under a point, the one whose middle line lies nearest, or -1.</summary>
        private int MarkingArrowAt(OmsiMapPoint point)
        {
            if (markingSet == null)
                return -1;
            var local = WorldToObject(point);
            var best = -1;
            var bestAcross = 1.6;
            for (var arrow = 0; arrow < markingSet.Arrows.Count; arrow++)
            {
                if (!OmsiJunctionMarkings.ArrowFrame(markingAnchors, markingSet.Arrows[arrow], out var tail, out var direction, out _))
                    continue;
                var dx = local[0] - tail[0];
                var dy = local[1] - tail[1];
                var along = dx * direction[0] + dy * direction[1];
                var across = Math.Abs(dx * direction[1] - dy * direction[0]);
                if (along < -0.3 || along > OmsiJunctionMarkings.ArrowLength + 0.3 || across > bestAcross)
                    continue;
                best = arrow;
                bestAcross = across;
            }
            return best;
        }

        /// <summary>
        /// The arrow the chosen kind would make in the lane under a point, its middle at the point to half a metre, at least
        /// at the mouth; null off the lanes.
        /// </summary>
        private OmsiMarkingArrow ArrowAt(OmsiMapPoint point)
        {
            if (markingSet == null || !markingOptions.ArrowKind.HasValue)
                return null;
            var local = WorldToObject(point);
            // Up to the end of an arm's approach with a left-turn lane, else a little beyond its mouth (the frame says how far).
            var lane = OmsiJunctionMarkings.LaneAt(markingFrame, markingAnchors, local[0], local[1]);
            if (lane == null)
                return null;
            var outX = -Math.Sin(lane[0].InwardDegrees * Math.PI / 180.0);
            var outY = -Math.Cos(lane[0].InwardDegrees * Math.PI / 180.0);
            var along = (local[0] - (lane[0].X + lane[1].X) / 2.0) * outX + (local[1] - (lane[0].Y + lane[1].Y) / 2.0) * outY;
            return new OmsiMarkingArrow
            {
                From = lane[0].Key, To = lane[1].Key, Kind = markingOptions.ArrowKind.Value, Outward = !markingFrame.RunsIn(lane[0], lane[1]),
                Distance = Math.Max(0.0, Math.Round((along - OmsiJunctionMarkings.ArrowLength / 2.0) * 2.0) / 2.0)
            };
        }

        private void SelectMarkingArrow(int arrow)
        {
            markingFrom = -1;
            markingSelected = -1;
            markingPiece = -1;
            markingArea = -1;
            markingArrow = arrow;
            markingOptions.ShowArrow(markingSet.Arrows[arrow]);
            UpdateMarkingPreview();
            SetStatus(Loc.T("markings.status.arrow_selected", ("arrow", MarkingTexts.ArrowInlineName(markingSet.Arrows[arrow].Kind))));
        }

        /// <summary>The junction was made again or taken back, such as by undo: its markings are read anew.</summary>
        private void RefreshMarkingTarget()
        {
            if (markingJunction == null || markingTile == null)
                return;
            if (!markingTile.Objects.Contains(markingJunction))
            {
                ClearMarkingTarget();
                UpdateMarkingPreview();
                return;
            }
            if (markingSet == null || !string.Equals(markingTargetAsset, markingJunction.AssetPath, StringComparison.OrdinalIgnoreCase))
            {
                // A target that cannot be read again has said why once; it is let go, so the next pointer move does not try it again.
                if (!TargetMarkingJunction(markingTile, markingJunction))
                {
                    ClearMarkingTarget();
                    UpdateMarkingPreview();
                }
            }
        }

        private string PlainRoadTexture()
        {
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            return OmsiRelativePath.ResolveExistingAssetPath(root, PlainAsphalt);
        }

        /// <summary>A point of an object's frame (x right, y forward) in world metres; pitch and bank are left out, as junctions keep them at 0.</summary>
        private OmsiMapPoint ObjectToWorld(OmsiTileSummary tile, OmsiObjectRecord record, double x, double y)
        {
            var centre = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, record.LocalX, record.LocalY, currentSummary.TileSizeMeters);
            var heading = record.HeadingDegrees * Math.PI / 180.0;
            return new OmsiMapPoint(centre.X + x * Math.Cos(heading) + y * Math.Sin(heading), centre.Y - x * Math.Sin(heading) + y * Math.Cos(heading));
        }

        /// <summary>A line's centre in world metres, or null when its anchors are gone.</summary>
        private OmsiMapPoint[] MarkingPolyline(OmsiMarkingLine line)
        {
            var path = OmsiJunctionMarkings.Path(markingFrame, markingAnchors, line);
            if (path == null)
                return null;
            var points = new OmsiMapPoint[path.Count];
            for (var index = 0; index < path.Count; index++)
                points[index] = ObjectToWorld(markingTile, markingJunction, path[index][0], path[index][1]);
            return points;
        }

        // World polylines of the junction's lines and of the pieces of its lines, kept while nothing they derive from changes: the
        // set (a new anchor list at every change, also while a point is dragged), the junction's place and the pieces.
        private OmsiMarkingSet markingCacheSet;
        private List<OmsiMarkingAnchor> markingCacheAnchors;
        private List<OmsiMarkingPiece> markingCachePieces;
        private double markingCacheX;
        private double markingCacheY;
        private double markingCacheHeading;
        private OmsiMapPoint[][] markingLineCache;
        private bool[] markingLineCached;
        private OmsiMapPoint[][] markingPieceCache;
        private bool[] markingPieceCached;

        /// <summary>Drops the polylines kept when the set, the junction or its place is another than they were made from.</summary>
        private void EnsureMarkingCache()
        {
            if (markingLineCache != null && ReferenceEquals(markingCacheSet, markingSet) && ReferenceEquals(markingCacheAnchors, markingAnchors) &&
                ReferenceEquals(markingCachePieces, markingPieces) && markingCacheX == markingJunction.LocalX && markingCacheY == markingJunction.LocalY &&
                markingCacheHeading == markingJunction.HeadingDegrees && markingLineCache.Length == markingSet.Lines.Count && markingPieceCache.Length == markingPieces.Count)
                return;
            markingCacheSet = markingSet;
            markingCacheAnchors = markingAnchors;
            markingCachePieces = markingPieces;
            markingCacheX = markingJunction.LocalX;
            markingCacheY = markingJunction.LocalY;
            markingCacheHeading = markingJunction.HeadingDegrees;
            markingLineCache = new OmsiMapPoint[markingSet.Lines.Count][];
            markingLineCached = new bool[markingLineCache.Length];
            markingPieceCache = new OmsiMapPoint[markingPieces.Count][];
            markingPieceCached = new bool[markingPieceCache.Length];
        }

        /// <summary>A line of the junction by its place in the markings, in world metres (kept), or null when its anchors are gone.</summary>
        private OmsiMapPoint[] MarkingPolylineAt(int line)
        {
            EnsureMarkingCache();
            if (!markingLineCached[line])
            {
                markingLineCache[line] = MarkingPolyline(markingSet.Lines[line]);
                markingLineCached[line] = true;
            }
            return markingLineCache[line];
        }

        private double MarkingPickReach()
        {
            return mapCanvas != null && mapCanvas.ThreeDimensional
                ? Math.Max(0.5, mapCanvas.OrbitDistance * 0.015)
                : Math.Max(0.3, MarkingPickPixels * (mapCanvas?.MetersPerPixel ?? 1f));
        }

        /// <summary>The anchor nearest a point within reach, or -1.</summary>
        private int MarkingAnchorAt(OmsiMapPoint point)
        {
            var best = -1;
            var bestDistance = MarkingPickReach();
            for (var index = 0; index < markingAnchorPoints.Count; index++)
            {
                var distance = Distance(markingAnchorPoints[index], point);
                if (distance <= bestDistance)
                {
                    best = index;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>The piece of a line of the junction nearest a point within reach, by its place in markingPieces, or -1.</summary>
        private int MarkingPieceAt(OmsiMapPoint point)
        {
            if (markingSet == null)
                return -1;
            var best = -1;
            var bestDistance = MarkingPickReach();
            for (var piece = 0; piece < markingPieces.Count; piece++)
            {
                var points = PiecePolylineAt(piece);
                if (points == null)
                    continue;
                for (var index = 1; index < points.Length; index++)
                {
                    var distance = DistanceToSegment(point, points[index - 1], points[index]);
                    if (distance <= bestDistance)
                    {
                        best = piece;
                        bestDistance = distance;
                    }
                }
            }
            return best;
        }

        /// <summary>A piece of a line by its place in markingPieces, in world metres (kept), or null when the line's anchors are gone.</summary>
        private OmsiMapPoint[] PiecePolylineAt(int piece)
        {
            EnsureMarkingCache();
            if (!markingPieceCached[piece])
            {
                markingPieceCache[piece] = PiecePolyline(markingPieces[piece]);
                markingPieceCached[piece] = true;
            }
            return markingPieceCache[piece];
        }

        /// <summary>A piece of a line in world metres, or null when the line's anchors are gone.</summary>
        private OmsiMapPoint[] PiecePolyline(OmsiMarkingPiece piece)
        {
            var path = OmsiJunctionMarkings.Path(markingFrame, markingAnchors, markingSet.Lines[piece.Line]);
            if (path == null)
                return null;
            var cut = OmsiJunctionMarkings.Cut(path, piece.From, piece.To);
            var points = new OmsiMapPoint[cut.Count];
            for (var index = 0; index < cut.Count; index++)
                points[index] = ObjectToWorld(markingTile, markingJunction, cut[index][0], cut[index][1]);
            return points;
        }

        /// <summary>
        /// Changes the setting of a piece of a line: the one kept within the piece, or a new one at its middle. A setting that
        /// neither hides nor restyles its piece goes.
        /// </summary>
        private static void ChangePiece(OmsiMarkingLine line, OmsiMarkingPiece piece, Action<OmsiMarkingPieceSetting> change)
        {
            var setting = piece.LineLength > 0.0 ? line.SettingBetween(piece.From / piece.LineLength, piece.To / piece.LineLength) : null;
            if (setting == null)
            {
                setting = new OmsiMarkingPieceSetting { At = piece.Middle, Style = piece.Style == line.Style ? (OmsiMarkingStyle?)null : piece.Style, Hidden = piece.Hidden };
                line.Pieces.Add(setting);
            }
            change(setting);
            line.Pieces.RemoveAll(candidate => !candidate.Hidden && !candidate.Style.HasValue);
        }

        /// <summary>Puts the suggestion after the right of way in place of the junction's lines (at a road piece, the piece's own), as one undo step.</summary>
        private void SuggestMarkings()
        {
            if (markingIsPiece)
            {
                SuggestPieceMarkings();
                return;
            }
            if (markingMade == null || markingLayout == null)
            {
                SetStatusT("markings.status.first");
                return;
            }
            var lines = OmsiJunctionMarkings.Suggest(markingLayout);
            if (lines.Count == 0)
            {
                SetStatusT("markings.status.no_lanes", ("id", markingJunction.Id));
                return;
            }
            var replaced = markingSet.Lines.Count;
            // Areas stay where their corners still are; those at crossings of lines that go, go too.
            var trial = markingSet.Copy();
            trial.Lines.Clear();
            trial.Lines.AddRange(lines);
            var anchors = OmsiJunctionMarkings.AllAnchors(markingFrame, trial);
            var areas = CopyAreas();
            var gone = areas.RemoveAll(area => area.Corners.Exists(corner => !anchors.Exists(anchor => anchor.Key == corner)));
            // With ways through chosen with the lanes tool, the arrows show them; otherwise the arrows stay.
            var arrows = OmsiJunctionMarkings.SuggestArrows(markingLayout, markingMade.Connections);
            ApplyMarkings(lines, areas, arrows ?? CopyArrows(), -1, Loc.T("markings.done.suggested", ("lines", lines.Count), ("replaced", replaced), ("gone", gone),
                ("arrows", arrows != null ? arrows.Count : 0)));
        }

        private static double DistanceToSegment(OmsiMapPoint point, OmsiMapPoint a, OmsiMapPoint b)
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var lengthSquared = dx * dx + dy * dy;
            var t = lengthSquared < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared));
            return Distance(point, new OmsiMapPoint(a.X + dx * t, a.Y + dy * t));
        }

        /// <summary>A junction made in this project around a point, the nearest within its reach, or false; with <paramref name="withPieces"/> a road piece counts too.</summary>
        private bool MadeJunctionAt(OmsiMapPoint point, out OmsiTileSummary tile, out OmsiObjectRecord record, bool withPieces = false)
        {
            tile = null;
            record = null;
            var best = double.MaxValue;
            foreach (var candidateTile in currentSummary.Tiles)
                foreach (var candidate in candidateTile.Objects)
                {
                    if (!OmsiGeneratedJunction.IsMadeHere(candidate.AssetPath))
                        continue;
                    var centre = OmsiMapGeometry.TileLocalToWorld(candidateTile.X, candidateTile.Y, candidate.LocalX, candidate.LocalY, currentSummary.TileSizeMeters);
                    var distance = Distance(centre, point);
                    // Far objects are left before their file is read: a road piece reaches as far as its main road runs either side of its mouth.
                    if (distance >= best || distance > (withPieces ? 80.0 : 40.0))
                        continue;
                    var piece = withPieces && IsRoadPiece(candidate);
                    if (distance > (piece ? 80.0 : 40.0))
                        continue;
                    if (!piece && MadeJunction(candidate.AssetPath) == null)
                        continue;
                    // Within the reach of its farthest connection point.
                    var reach = 0.0;
                    foreach (var port in Junctions().Ports(candidateTile, candidate, currentSummary.TileSizeMeters))
                        reach = Math.Max(reach, Distance(port.Position, centre));
                    if (distance > reach + 1.0)
                        continue;
                    best = distance;
                    tile = candidateTile;
                    record = candidate;
                }
            return record != null;
        }

        /// <summary>Shows the anchors, the junction's lines, the selected one and the line being drawn to the pointer.</summary>
        private void UpdateMarkingPreview()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ShowMarkingPreview();
            watch.Stop();
            RecordMarkingPreviewCost(watch.Elapsed.TotalMilliseconds);
        }

        private void ShowMarkingPreview()
        {
            if (mapCanvas == null || activeTool != EditorTool.Markings)
                return;
            RefreshMarkingTarget();
            if (markingJunction == null)
            {
                mapCanvas.ClearRoadPreview();
                markingOptions?.ShowPlan(string.Empty, false);
                return;
            }
            var dragging = MarkingDragging;
            var shiftHeld = MarkingShiftHeld;
            // An anchor under the pointer lights up with Shift too: a click there still takes it, Shift only turns the snapping off.
            markingHover = roadPointer.HasValue && !dragging ? MarkingAnchorAt(roadPointer.Value) : -1;
            // A click on free carriageway would set a point (or take the anchor it snaps onto), unless it selects something or a line or area is not begun.
            OmsiMarkingSnap placeSnap = null;
            var begun = markingFrom >= 0 || markingCorners.Count > 0;
            if (!dragging && markingHover < 0 && roadPointer.HasValue && !markingOptions.ArrowKind.HasValue && markingSelected < 0 && markingArea < 0 && markingArrow < 0 &&
                (begun || MarkingPieceAt(roadPointer.Value) < 0 && MarkingArrowAt(roadPointer.Value) < 0 && MarkingAreaAt(roadPointer.Value) < 0))
            {
                placeSnap = SnapMarking(roadPointer.Value, shiftHeld, markingSet);
                if (placeSnap != null && placeSnap.AnchorKey != null)
                    markingHover = markingAnchors.FindIndex(candidate => candidate.Key == placeSnap.AnchorKey);
            }
            ShowMarkingSnapTarget(dragging ? markingDragSnap : markingHover < 0 ? placeSnap : null);
            mapCanvas.SetMarkingAnchors(markingAnchorPoints, markingAnchorHeights, markingHover, markingFrom, markingAnchorKinds);
            var lines = new List<OmsiMapPoint[]>();
            for (var line = 0; line < markingSet.Lines.Count; line++)
            {
                var points = MarkingPolylineAt(line);
                if (points != null && line != markingSelected)
                    lines.Add(points);
            }
            for (var area = 0; area < markingSet.Areas.Count; area++)
            {
                var points = AreaPolygon(markingSet.Areas[area]);
                if (points != null && area != markingArea)
                    lines.Add(points);
            }
            for (var arrow = 0; arrow < markingSet.Arrows.Count; arrow++)
            {
                var parts = arrow != markingArrow ? ArrowLines(markingSet.Arrows[arrow]) : null;
                if (parts != null)
                    lines.AddRange(parts);
            }
            // The lines are many points each; no dots at them.
            mapCanvas.SetRoadGuides(lines, false);

            var shown = new List<OmsiMapPoint[]>();
            string plan;
            if (markingCorners.Count > 0)
            {
                // With the anchor under the pointer as the next corner, the area shows as it would be closed.
                var corners = new List<int>(markingCorners);
                if (markingHover >= 0 && !corners.Contains(markingHover))
                    corners.Add(markingHover);
                var outline = new OmsiMarkingArea();
                foreach (var corner in corners)
                    outline.Corners.Add(markingAnchors[corner].Key);
                var polygon = corners.Count >= 3 ? AreaPolygon(outline) : null;
                if (polygon != null)
                    shown.Add(polygon);
                else
                {
                    var open = new List<OmsiMapPoint>();
                    foreach (var corner in corners)
                        open.Add(markingAnchorPoints[corner]);
                    if (markingHover < 0 && roadPointer.HasValue)
                        open.Add(placeSnap != null ? ObjectToWorld(markingTile, markingJunction, placeSnap.X, placeSnap.Y) : roadPointer.Value);
                    if (open.Count >= 2)
                        shown.Add(open.ToArray());
                }
                plan = markingHover >= 0 && markingHover == markingCorners[0] && markingCorners.Count >= 3
                    ? Loc.T("markings.plan.close", ("fill", MarkingTexts.FillInlineName(markingOptions.AreaFill ?? OmsiMarkingFill.Hatched)))
                    : placeSnap != null ? PointPlan(placeSnap) : Loc.T("markings.plan.next");
            }
            else if (markingArea >= 0)
            {
                var polygon = AreaPolygon(markingSet.Areas[markingArea]);
                if (polygon != null)
                    shown.Add(polygon);
                plan = Loc.T("markings.plan.area_selected", ("fill", MarkingTexts.FillInlineName(markingSet.Areas[markingArea].Fill)),
                    ("striped", MarkingTexts.FillHasAngle(markingSet.Areas[markingArea].Fill)));
            }
            else if (markingArrow >= 0)
            {
                var parts = ArrowLines(markingSet.Arrows[markingArrow]);
                if (parts != null)
                    shown.AddRange(parts);
                plan = Loc.T("markings.plan.arrow_selected", ("arrow", MarkingTexts.ArrowInlineName(markingSet.Arrows[markingArrow].Kind)));
            }
            else if (markingFrom >= 0)
            {
                var from = markingAnchors[markingFrom];
                var selectedPoint = markingPointKey != null;
                if (markingHover >= 0 && markingHover != markingFrom)
                {
                    var preview = MarkingPolyline(new OmsiMarkingLine
                    {
                        From = from.Key, To = markingAnchors[markingHover].Key, Style = markingOptions.Style, Curvature = markingOptions.Curvature
                    });
                    if (preview != null)
                        shown.Add(preview);
                    plan = Loc.T("markings.plan.draw", ("style", MarkingTexts.StyleInlineName(markingOptions.Style)));
                }
                else if (selectedPoint && placeSnap == null)
                {
                    if (roadPointer.HasValue)
                        shown.Add(new[] { markingAnchorPoints[markingFrom], roadPointer.Value });
                    plan = Loc.T("markings.plan.point_selected", ("key", markingPointKey));
                }
                else
                {
                    if (roadPointer.HasValue)
                        shown.Add(new[] { markingAnchorPoints[markingFrom], placeSnap != null ? ObjectToWorld(markingTile, markingJunction, placeSnap.X, placeSnap.Y) : roadPointer.Value });
                    // On the start of the line itself a click lets go of it.
                    plan = placeSnap != null && placeSnap.AnchorKey == from.Key ? Loc.T("markings.status.let_go")
                        : placeSnap != null ? PointPlan(placeSnap) : Loc.T("markings.plan.end");
                }
            }
            else if (markingSelected >= 0)
            {
                // In piece scope only the clicked piece shows as selected, else the whole line.
                var piece = markingPiece >= 0 && markingPiece < markingPieces.Count && markingOptions.PieceScope ? PiecePolylineAt(markingPiece) : null;
                var selectedLine = piece ?? MarkingPolylineAt(markingSelected);
                if (selectedLine != null)
                    shown.Add(selectedLine);
                var count = markingPieces.FindAll(candidate => candidate.Line == markingSelected).Count;
                plan = Loc.T("markings.plan.line_selected", ("style", MarkingTexts.StyleInlineName(markingSet.Lines[markingSelected].Style)), ("pieces", count > 1 ? count : 0));
            }
            else if (markingOptions.ArrowKind.HasValue)
            {
                // The arrow a click would lay, in the lane under the pointer.
                var candidate = roadPointer.HasValue ? ArrowAt(roadPointer.Value) : null;
                var parts = candidate != null ? ArrowLines(candidate) : null;
                if (parts != null)
                    shown.AddRange(parts);
                plan = parts != null
                    ? Loc.T("markings.plan.lay", ("distance", candidate.Distance), ("outward", candidate.Outward ? "yes" : "no"))
                    : Loc.T("markings.plan.arrow_point");
            }
            else if (markingOptions.AreaFill.HasValue)
                plan = placeSnap != null && markingHover < 0 ? PointPlan(placeSnap) : Loc.T(markingHover >= 0 ? "markings.plan.area_start" : "markings.plan.area_pick"); // i18n:keys
            else
                plan = placeSnap != null && markingHover < 0 ? PointPlan(placeSnap) : Loc.T(markingHover >= 0 ? "markings.plan.line_start" : "markings.plan.line_pick"); // i18n:keys
            if (dragging)
                plan = markingDragPlan;
            mapCanvas.SetRoadPreview(shown, true, null, null, null);
            markingOptions.ShowPlan(plan, dragging && markingDragProblem);
        }

        /// <summary>What a click would do on free carriageway: set a point, where it snaps to, or set it freely with Shift.</summary>
        private static string PointPlan(OmsiMarkingSnap snap)
        {
            // A snap onto an anchor or point sets no point: the click takes that anchor.
            if (snap.SnappedTo == "anchor")
                return Loc.T("markings.plan.point_take");
            return Loc.T("markings.plan.point_set", ("snapped", snap.SnappedTo != null ? "yes" : "no"), ("kind", MarkingSnapKind(snap)));
        }

        /// <summary>A click with the markings tool: picks anchors, sets points, draws a line between two anchors, selects a line or another junction.</summary>
        private void ClickMarking(double x, double y)
        {
            if (currentSummary == null)
                return;
            // Shift only turns the snapping off; a click within reach of an anchor or point still takes it.
            var free = roadClickShift;
            roadClickShift = false;
            var point = new OmsiMapPoint(x, y);
            roadPointer = point;
            RefreshMarkingTarget();
            if (!CanEdit)
            {
                SetStatus(ReadOnlyMessage("readonly.action.draw_markings"));
                return;
            }
            // With an arrow kind chosen a click selects an arrow or lays one in the lane under it.
            if (markingJunction != null && markingOptions.ArrowKind.HasValue)
            {
                var arrowHit = MarkingArrowAt(point);
                if (arrowHit >= 0)
                {
                    SelectMarkingArrow(arrowHit);
                    return;
                }
                var arrow = ArrowAt(point);
                if (arrow != null)
                {
                    var arrows = CopyArrows();
                    arrows.Add(arrow);
                    ApplyMarkings(CopyMarkings(), CopyAreas(), arrows, -1, Loc.T("markings.done.arrow_laid", ("arrow", MarkingTexts.ArrowInlineName(arrow.Kind))));
                    return;
                }
            }
            var anchor = markingJunction != null && !markingOptions.ArrowKind.HasValue ? MarkingAnchorAt(point) : -1;
            if (anchor >= 0)
            {
                ClickMarkingAnchor(anchor);
                return;
            }
            // With a line or an area begun a click on the carriageway goes on with it; else it may select a line, an arrow or an area.
            var begun = markingFrom >= 0 || markingCorners.Count > 0;
            var hit = markingJunction != null && !begun ? MarkingPieceAt(point) : -1;
            if (hit >= 0)
            {
                markingFrom = -1;
                markingArea = -1;
                markingArrow = -1;
                markingPointKey = null;
                markingPiece = hit;
                markingSelected = markingPieces[hit].Line;
                markingOptions.ShowLine(markingSet.Lines[markingSelected], markingPieces[hit], MarkingCurvatureApplies(markingSet.Lines[markingSelected]));
                UpdateMarkingPreview();
                SetStatus(Loc.T("markings.status.line_selected", ("style", MarkingTexts.StyleInlineName(markingSet.Lines[markingSelected].Style))));
                return;
            }
            var arrowAt = markingJunction != null && !begun ? MarkingArrowAt(point) : -1;
            if (arrowAt >= 0)
            {
                SelectMarkingArrow(arrowAt);
                return;
            }
            var areaHit = markingJunction != null && !begun ? MarkingAreaAt(point) : -1;
            if (areaHit >= 0)
            {
                markingFrom = -1;
                markingSelected = -1;
                markingPiece = -1;
                markingArrow = -1;
                markingPointKey = null;
                markingArea = areaHit;
                markingOptions.ShowArea(markingSet.Areas[areaHit]);
                UpdateMarkingPreview();
                SetStatus(Loc.T("markings.status.area_selected", ("fill", MarkingTexts.FillInlineName(markingSet.Areas[areaHit].Fill)),
                    ("striped", MarkingTexts.FillHasAngle(markingSet.Areas[areaHit].Fill))));
                return;
            }
            // Free carriageway: a point is set, unless something is selected, which the click lets go of first.
            var somethingSelected = markingSelected >= 0 || markingArea >= 0 || markingArrow >= 0;
            if (markingJunction != null && !markingOptions.ArrowKind.HasValue && !somethingSelected && PlaceMarkingPoint(point, free))
                return;
            if (markingCorners.Count > 0)
            {
                SetStatusT("markings.status.area_next");
                return;
            }
            if (MadeJunctionAt(point, out var tile, out var record, true) && !ReferenceEquals(record, markingJunction))
            {
                if (TargetMarkingJunction(tile, record))
                    KeepMarkingJunctionClear();
                return;
            }
            markingFrom = -1;
            markingSelected = -1;
            markingArea = -1;
            markingArrow = -1;
            markingPointKey = null;
            markingOptions.ShowLine(null, null);
            UpdateMarkingPreview();
            if (markingJunction == null)
                SetStatusT("markings.status.only_made");
        }

        /// <summary>
        /// A click on an anchor or a point: starts a line from it (a point is selected at the same time), ends the line begun at it, takes
        /// it as the next corner of an area, or lets it go when it is the start already.
        /// </summary>
        private void ClickMarkingAnchor(int anchor)
        {
            markingSelected = -1;
            markingArea = -1;
            markingArrow = -1;
            markingOptions.ShowLine(null, null);
            var isPoint = markingAnchors[anchor].IsFree;
            if (markingOptions.AreaFill.HasValue)
            {
                markingFrom = -1;
                markingPointKey = null;
                ClickAreaCorner(anchor);
                return;
            }
            if (markingFrom < 0 || markingFrom == anchor)
            {
                markingFrom = markingFrom == anchor ? -1 : anchor;
                markingPointKey = markingFrom >= 0 && isPoint ? markingAnchors[anchor].Key : null;
                var point = markingPointKey != null ? MarkingPointOf(markingPointKey) : null;
                if (point != null)
                    markingOptions.ShowPoint(point);
                UpdateMarkingPreview();
                if (point != null)
                    SetStatus(Loc.T("markings.status.point_selected", ("key", point.Key)));
                else
                    SetStatusT(markingFrom >= 0 ? "markings.status.line_end" : "markings.status.let_go"); // i18n:keys
                return;
            }
            markingPointKey = null;
            var line = new OmsiMarkingLine
            {
                From = markingAnchors[markingFrom].Key, To = markingAnchors[anchor].Key, Style = markingOptions.Style, Curvature = markingOptions.Curvature
            };
            markingFrom = -1;
            var lines = CopyMarkings();
            lines.Add(line);
            ApplyMarkings(lines, CopyAreas(), -1, Loc.T("markings.done.line_drawn", ("style", MarkingTexts.StyleInlineName(line.Style))));
        }

        private List<OmsiMarkingLine> CopyMarkings()
        {
            var lines = new List<OmsiMarkingLine>();
            foreach (var line in markingSet.Lines)
                lines.Add(line.Copy());
            return lines;
        }

        private void DeleteSelectedMarking()
        {
            if (markingSet == null)
                return;
            if (markingPointKey != null)
            {
                DeleteSelectedMarkingPoint();
                return;
            }
            if (markingArrow >= 0)
            {
                var keptArrows = CopyArrows();
                keptArrows.RemoveAt(markingArrow);
                markingArrow = -1;
                ApplyMarkings(CopyMarkings(), CopyAreas(), keptArrows, -1, Loc.T("markings.done.arrow_deleted"));
                return;
            }
            if (markingArea >= 0)
            {
                var kept = CopyAreas();
                kept.RemoveAt(markingArea);
                markingArea = -1;
                ApplyMarkings(CopyMarkings(), kept, -1, Loc.T("markings.done.area_deleted"));
                return;
            }
            if (markingSelected < 0)
                return;
            var lines = CopyMarkings();
            var gone = lines[markingSelected].Ends;
            lines.RemoveAt(markingSelected);
            bool AtItsCrossing(string key) => OmsiMarkingSet.IsCrossingOf(key, gone);
            // Lines and areas drawn from a crossing of this line lose their anchor and go with it.
            var dependent = lines.RemoveAll(line => AtItsCrossing(line.From) || AtItsCrossing(line.To));
            var areas = CopyAreas();
            var dependentAreas = areas.RemoveAll(area => area.Corners.Exists(AtItsCrossing));
            ApplyMarkings(lines, areas, -1, Loc.T("markings.done.line_deleted", ("dependent", dependent), ("areas", dependentAreas)));
        }

        /// <summary>Switches to the next marking of the chosen kind, for the next one or the selected one, as Y does.</summary>
        private void NextMarkingStyle()
        {
            if (markingOptions == null)
                return;
            markingOptions.ChooseNext();
            SetStatus(Loc.T("markings.status.choice", ("choice", markingOptions.ChoiceName)));
        }

        /// <summary>
        /// Makes the junction again with these markings under Sceneryobjects\Mapforge and puts it in place of the old one, as
        /// one undo step, with its arrows as they are.
        /// </summary>
        private void ApplyMarkings(List<OmsiMarkingLine> lines, List<OmsiMarkingArea> areas, int select, string done, int selectArea = -1)
        {
            ApplyMarkings(lines, areas, CopyArrows(), select, done, selectArea);
        }

        /// <summary>
        /// Makes the junction again with these markings under Sceneryobjects\Mapforge and puts it in place of the old one, as
        /// one undo step; <paramref name="select"/> is the line to keep selected, <paramref name="selectArea"/> the area and
        /// <paramref name="selectArrow"/> the arrow, each -1 for none.
        /// </summary>
        private void ApplyMarkings(List<OmsiMarkingLine> lines, List<OmsiMarkingArea> areas, List<OmsiMarkingArrow> arrows, int select, string done,
            int selectArea = -1, int selectArrow = -1)
        {
            // The points and the entries of the points line that could not be read stay as they are.
            var set = new OmsiMarkingSet();
            set.Lines.AddRange(lines);
            set.Areas.AddRange(areas);
            set.Arrows.AddRange(arrows);
            set.Points.AddRange(markingSet.Points.ConvertAll(point => point.Copy()));
            set.UnreadPointEntries.AddRange(markingSet.UnreadPointEntries);
            ApplyMarkingSet(set, done, select, selectArea, selectArrow);
        }

        /// <summary>
        /// Makes the junction (or the road piece) again with a whole set of markings, the points too, as one undo step.
        /// <paramref name="selectPoint"/> is the key of the point to keep selected (and take as the start of the next line);
        /// <paramref name="cornerKeys"/> the anchors of an area being outlined, which stay chosen through the rebuild. At a road piece
        /// <paramref name="cutEdgeLine"/> is the edge line choice to build with (null keeps the piece's), <paramref name="notes"/> what the
        /// status line adds (findings of Auto); <paramref name="presetAuto"/> sets the switches of Auto to what the rebuilt piece holds (after Auto).
        /// A hand edit builds with the edge line choice only when the user touched its switch.
        /// </summary>
        private void ApplyMarkingSet(OmsiMarkingSet set, string done, int select = -1, int selectArea = -1, int selectArrow = -1, string selectPoint = null,
            IList<string> cornerKeys = null, bool? cutEdgeLine = null, IList<string> notes = null, bool presetAuto = false)
        {
            if (!CanEdit)
            {
                SetStatus(ReadOnlyMessage("readonly.action.draw_markings"));
                return;
            }
            var record = markingJunction;
            double? pieceAt = markingPiece >= 0 && markingPiece < markingPieces.Count ? markingPieces[markingPiece].Middle : (double?)null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            OmsiRoadPieceModel builtPiece = null;
            if (markingIsPiece && !cutEdgeLine.HasValue)
                cutEdgeLine = markingOptions.CutEdgeLineChosen;
            markingPlanMilliseconds = markingSessionMilliseconds = markingPushMilliseconds = markingDefinitionMilliseconds = 0.0;
            markingWritten = null;
            lastTerrainRefitMilliseconds = 0.0;
            var collections = GC.CollectionCount(0);
            var assetPath = markingIsPiece ? RebuildMarkedPiece(set, record, cutEdgeLine, out builtPiece) : RebuildMarkedJunction(set, record);
            if (assetPath == null)
                return;
            var rebuildMilliseconds = watch.Elapsed.TotalMilliseconds;
            markingSelected = -1;
            markingArea = -1;
            markingArrow = -1;
            markingPointKey = null;
            var targeted = markingIsPiece
                ? TargetMarkingPiece(markingTile, record, builtPiece, presetAuto)
                : TargetMarkingJunction(markingTile, record);
            if (!targeted)
            {
                // The rebuilt object cannot be read again and has said why; the old set and frame must not stay, and the message stays.
                ClearMarkingTarget();
                UpdateMarkingPreview();
                return;
            }
            var targetMilliseconds = watch.Elapsed.TotalMilliseconds - rebuildMilliseconds;
            if (selectPoint != null && MarkingPointOf(selectPoint) != null)
                SelectMarkingPoint(selectPoint);
            if (cornerKeys != null)
            {
                markingCorners.Clear();
                foreach (var key in cornerKeys)
                {
                    var corner = markingAnchors.FindIndex(candidate => candidate.Key == key);
                    if (corner >= 0)
                        markingCorners.Add(corner);
                }
                UpdateMarkingPreview();
            }
            if (selectArea >= 0 && selectArea < markingSet.Areas.Count)
            {
                markingArea = selectArea;
                markingOptions.ShowArea(markingSet.Areas[selectArea]);
                UpdateMarkingPreview();
            }
            if (selectArrow >= 0 && selectArrow < markingSet.Arrows.Count)
            {
                markingArrow = selectArrow;
                markingOptions.ShowArrow(markingSet.Arrows[selectArrow]);
                UpdateMarkingPreview();
            }
            if (select >= 0 && select < markingSet.Lines.Count)
            {
                markingSelected = select;
                // The piece clicked stays selected where it still is: the one of its line round the point it was at.
                markingPiece = -1;
                if (pieceAt.HasValue)
                    for (var index = 0; index < markingPieces.Count; index++)
                        if (markingPieces[index].Line == select && markingPieces[index].LineLength > 0.0 &&
                            pieceAt.Value >= markingPieces[index].From / markingPieces[index].LineLength && pieceAt.Value <= markingPieces[index].To / markingPieces[index].LineLength)
                            markingPiece = index;
                markingOptions.ShowLine(markingSet.Lines[select], markingPiece >= 0 ? markingPieces[markingPiece] : null, MarkingCurvatureApplies(markingSet.Lines[select]));
                UpdateMarkingPreview();
            }
            var status = Loc.T(markingIsPiece ? "markings.status.done_piece" : "markings.status.done", ("done", done), ("id", record.Id), // i18n:keys
                ("lines", markingSet.Lines.Count), ("areas", markingSet.Areas.Count), ("arrows", markingSet.Arrows.Count), ("name", Path.GetFileNameWithoutExtension(assetPath)));
            if (notes != null)
                foreach (var note in notes)
                    status += " " + note;
            SetStatus(status);
            if (markingIsPiece)
                Debug.Log("Marking edit: rebuilt and put in place in " + rebuildMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms (build " +
                          markingPlanMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms, session " + markingSessionMilliseconds.ToString("0", CultureInfo.InvariantCulture) +
                          " ms, undo step and refresh " + markingPushMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms of which terrain fitted again " +
                          lastTerrainRefitMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms), target read again in " +
                          targetMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms, ready in " +
                          watch.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms (piece #" + record.Id + "); " +
                          (markingWritten != null ? markingWritten.Describe() : "nothing written") + ", definition read again in " +
                          markingDefinitionMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms, garbage collections " +
                          (GC.CollectionCount(0) - collections).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Makes the star junction again with these markings under Sceneryobjects\Mapforge and puts it in place of the old one, as one undo
        /// step; its asset path, or null with the reason shown when it stays as it is.
        /// </summary>
        private string RebuildMarkedJunction(OmsiMarkingSet set, OmsiObjectRecord record)
        {
            var made = markingMade;
            var rebuild = OmsiJunctionRebuild.Prepare(currentSummary, Junctions(), made, markingTile, record);
            if (rebuild == null)
            {
                SetStatusT("lanes.status.mismatch", ("id", record.Id));
                return null;
            }
            var plain = PlainRoadTexture();
            var turn = rebuild.PlanTurn(0, made.Arms[0].HeadingDegrees, plain);
            if (turn.HasErrors)
            {
                SetStatusT("lanes.status.stays", ("id", record.Id), ("reason", turn.Problem ?? Loc.T("lanes.stays.default")));
                return null;
            }
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            string assetPath;
            try
            {
                assetPath = WriteMadeObject(root, made.Name, WithSignalReport(OmsiJunctionGenerator.Junction(turn.Arms, plain, "Mapforge " + made.Name, set.Lines, set.Areas, set.Arrows, made.Connections, made.Signals, set.Points, set.UnreadPointEntries, made.Wear)), record.AssetPath);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                SetStatusT("lanes.status.rebuild_failed", ("reason", exception.Message));
                return null;
            }
            OmsiJunctionInsertionResult result;
            try
            {
                result = session.RebuildJunction(currentSummary, rebuild, turn, assetPath);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                RemoveUnplacedObject(root, assetPath, exception);
                RefreshAfterChange(null);
                SetStatusT("lanes.status.rebuild_failed_id", ("id", record.Id), ("reason", exception.Message));
                return null;
            }
            if (!result.Succeeded)
            {
                RemoveUnplacedObject(root, assetPath);
                RefreshAfterChange(null);
                SetStatus(Loc.T("lanes.status.stays_refs", ("id", record.Id), ("references", DescribeReferences(result.Blockers))));
                return null;
            }
            var steps = new List<object>(result.Steps);
            foreach (var step in steps)
                if (step is OmsiSplineChange change)
                    RefreshSplineViews(change);
            roadPorts = null;
            // The junction as made now is the one worked on: the refresh in PushSteps does not read it again, the caller does once.
            markingTargetAsset = assetPath;
            PushSteps(steps, Loc.T("markings.step", ("id", record.Id)));
            return assetPath;
        }

        /// <summary>
        /// Makes the road piece again with these markings and puts it in place of the old one, as one undo step: its paths, rules and
        /// station links stay (markings change nothing of its layout). Its asset path, or null with the reason shown when it stays as it is.
        /// </summary>
        private string RebuildMarkedPiece(OmsiMarkingSet set, OmsiObjectRecord record, bool? cutEdgeLine, out OmsiRoadPieceModel built)
        {
            built = null;
            OmsiRoadPieceEdit edit;
            var stage = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                edit = OmsiRoadPieceEditing.PlanMarkings(markingPieceDefinition, set, cutEdgeLine, ReadInstalledFile);
                markingPlanMilliseconds = stage.Elapsed.TotalMilliseconds;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException || exception is FormatException)
            {
                Debug.LogException(exception);
                SetStatusT("roadpiece.status.refused", ("id", record.Id), ("reason", exception.Message));
                return null;
            }
            if (!edit.CanApply)
            {
                if (edit.Problem != null)
                    SetStatusT("roadpiece.status.refused", ("id", record.Id), ("reason", PieceEditProblemText(edit)));
                else
                    SetStatusT("roadpiece.status.port_moved", ("id", record.Id), ("shift", edit.PortShiftMeters));
                return null;
            }
            OmsiRoadPieceRebuildResult result;
            stage.Restart();
            try
            {
                result = session.RebuildRoadPiece(currentSummary, markingTile, record, edit.Model, currentProjectName);
                markingSessionMilliseconds = stage.Elapsed.TotalMilliseconds;
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                RefreshAfterChange(null);
                SetStatusT("roadpiece.status.failed", ("id", record.Id), ("reason", exception.Message));
                return null;
            }
            if (!result.Succeeded)
            {
                SetStatusT("roadpiece.status.blocked", ("id", record.Id), ("reasons", string.Join("; ", result.Blockers)));
                return null;
            }
            ForgetPiecePlans();
            // The piece as built now is the target: the refresh in PushSteps finds its file the one worked on and does not build it again;
            // the caller lays out the anchors from the model built here.
            markingTargetAsset = result.AssetPath;
            markingWritten = result.Written;
            RememberMadeObject(OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), result.Written);
            stage.Restart();
            markingPieceDefinition = PieceDefinition(result.AssetPath) ?? markingPieceDefinition;
            markingDefinitionMilliseconds = stage.Elapsed.TotalMilliseconds;
            markingPieceModel = edit.Model;
            stage.Restart();
            PushSteps(new List<object> { result.Change }, Loc.T("markings.step.piece", ("id", record.Id)));
            markingPushMilliseconds = stage.Elapsed.TotalMilliseconds;
            built = edit.Model;
            return result.AssetPath;
        }

        /// <summary>
        /// Puts the suggestion of Auto markings at a road piece in place of its lines (ADR 106, markings at road pieces): the give-way
        /// marking, red cycle crossings and the edge line as the panel says (always chosen, never left open), as one undo step; the
        /// findings of Auto join the status line in the interface language.
        /// </summary>
        private void SuggestPieceMarkings()
        {
            if (markingPieceModel == null || markingSet == null)
            {
                SetStatusT("markings.status.first");
                return;
            }
            OmsiPieceMarkingSuggestion suggestion;
            try
            {
                suggestion = OmsiRoadPieceMarkings.Suggest(markingPieceModel, markingSet, markingOptions.PieceAutoOptions);
            }
            catch (ArgumentException exception)
            {
                Debug.LogException(exception);
                SetStatusT("roadpiece.status.refused", ("id", markingJunction.Id), ("reason", exception.Message));
                return;
            }
            var notes = new List<string>();
            foreach (var warning in suggestion.Warnings)
                notes.Add(PieceMarkingWarningText(warning));
            ApplyMarkingSet(suggestion.Markings, Loc.T("markings.done.suggested_piece", ("lines", suggestion.Markings.Lines.Count), ("replaced", suggestion.ReplacedLines),
                ("gone", suggestion.RemovedAreas)), cutEdgeLine: suggestion.CutEdgeLine, notes: notes, presetAuto: true);
        }

        /// <summary>A finding of Auto markings at a road piece in the interface language; one the OMSI module words anew stays as it says.</summary>
        private static string PieceMarkingWarningText(string warning)
        {
            if (warning == OmsiRoadPieceMarkings.TextureEdgeLineWarning)
                return Loc.T("markings.warning.texture_edge_line");
            if (warning == OmsiRoadPieceMarkings.NoEdgeAnchorWarning)
                return Loc.T("markings.warning.no_edge_anchor");
            if (warning == OmsiRoadPieceMarkings.UnmatchedCycleCrossingWarning)
                return Loc.T("markings.warning.unmatched_cycle_crossing");
            if (warning == OmsiRoadPieceMarkings.NoGiveWayLaneWarning)
                return Loc.T("markings.warning.no_give_way_lane");
            if (warning == OmsiRoadPieceMarkings.CutAtSidewalkCrossingWarning)
                return Loc.T("markings.warning.cut_at_sidewalk_crossing");
            return warning;
        }

        /// <summary>
        /// For command-line checks: opens the markings tool on the selected junction and, unless the argument is "show", draws
        /// lines given as <c>from-to:style</c>, separated by commas, such as <c>1.0.1-2.0.1:laneline,0.1.0-0.1.1:stop</c>, and
        /// areas given as <c>area:fill:corner+corner+corner[:angle]</c>, such as <c>area:hatched:1.0.0+1.0.2+1.1.2+1.1.0</c>,
        /// free points given as <c>point:arm:along:across[:place]</c>, <c>move:pN:arm:along:across[:place]</c> and <c>delpoint:pN</c>,
        /// and arrows given as <c>arrow:kind:from~to[:distance]</c>, such as <c>arrow:straightleft:1.1.0~1.1.1:2</c>. The
        /// status goes to the log as "Markings:".
        /// </summary>
        private void RunMarkingArgument(string argument)
        {
            SetTool(EditorTool.Markings);
            // Auto at a road piece takes the choices the command line gave, as the panel's buttons and switches would.
            if (markingIsPiece)
            {
                if (markingAutoGiveWay.HasValue)
                    markingOptions.ChooseGiveWay(markingAutoGiveWay.Value);
                markingOptions.SetPieceAutoSwitches(markingAutoRed, markingAutoCut);
                Debug.Log("Marking auto choices: " + JsonUtility.ToJson(new MarkingAutoChoices(markingOptions.PieceAutoOptions)));
            }
            markingAutoGiveWay = null;
            markingAutoRed = null;
            markingAutoCut = null;
            for (var index = 0; index < markingAnchors.Count; index++)
                Debug.Log("Marking anchor " + markingAnchors[index].Key + " (" + markingAnchors[index].Kind + ") at " +
                          markingAnchorPoints[index].X.ToString("0.0", CultureInfo.InvariantCulture) + ", " +
                          markingAnchorPoints[index].Y.ToString("0.0", CultureInfo.InvariantCulture));
            if (markingJunction != null && string.Equals(argument, "auto", StringComparison.OrdinalIgnoreCase))
                SuggestMarkings();
            else if (markingJunction != null && !argument.StartsWith("show", StringComparison.OrdinalIgnoreCase))
            {
                // The markings as they are, with their points, changed part by part and made again once.
                var work = markingSet.Copy();
                var lines = work.Lines;
                var areas = work.Areas;
                var arrows = work.Arrows;
                int pointsSet = 0, pointsMoved = 0, pointsDeleted = 0;
                foreach (var part in argument.Split(','))
                {
                    var pieces = part.Split(':');
                    // point:arm:along:across[:place] sets a point (its key goes to the log), move:pN:arm:along:across[:place] moves one, delpoint:pN deletes one.
                    if (pieces.Length >= 4 && pieces[0].Trim() == "point" && int.TryParse(pieces[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pointArm) &&
                        TryNumber(pieces[2], out var pointAlong) && TryNumber(pieces[3], out var pointAcross))
                    {
                        var pointKey = work.NextPointKey();
                        work.Points.Add(new OmsiMarkingPoint
                        {
                            Key = pointKey, Arm = pointArm, Along = pointAlong, Across = pointAcross,
                            SnapPlace = pieces.Length > 4 && OmsiMarkingPlace.IsKey(pieces[4].Trim()) ? pieces[4].Trim() : null
                        });
                        Debug.Log("Marking point " + pointKey + " at arm " + pointArm + ", " + pointAlong.ToString("0.###", CultureInfo.InvariantCulture) + " m along, " +
                                  pointAcross.ToString("0.###", CultureInfo.InvariantCulture) + " m across");
                        pointsSet++;
                        continue;
                    }
                    if (pieces.Length >= 5 && pieces[0].Trim() == "move" && work.Points.Find(candidate => candidate.Key == pieces[1].Trim()) is OmsiMarkingPoint moving &&
                        int.TryParse(pieces[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var moveArm) && TryNumber(pieces[3], out var moveAlong) &&
                        TryNumber(pieces[4], out var moveAcross))
                    {
                        moving.Arm = moveArm;
                        moving.Along = moveAlong;
                        moving.Across = moveAcross;
                        moving.SnapPlace = pieces.Length > 5 && OmsiMarkingPlace.IsKey(pieces[5].Trim()) ? pieces[5].Trim() : null;
                        pointsMoved++;
                        continue;
                    }
                    if (pieces.Length == 2 && pieces[0].Trim() == "delpoint" && OmsiMarkingPoint.IsPointKey(pieces[1].Trim()))
                    {
                        var removal = work.RemovePoint(pieces[1].Trim());
                        Debug.Log("Marking point " + pieces[1].Trim() + " deleted with " + removal.Lines + " lines and " + removal.Areas + " areas");
                        pointsDeleted++;
                        continue;
                    }
                    if (pieces.Length >= 3 && pieces[0].Trim() == "area" && OmsiMarkingFillInfo.ByKey(pieces[1].Trim()) is OmsiMarkingFillInfo fill)
                    {
                        var area = new OmsiMarkingArea { Fill = fill.Fill };
                        foreach (var corner in pieces[2].Split('+'))
                            area.Corners.Add(corner.Trim());
                        if (pieces.Length > 3 && double.TryParse(pieces[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var angle))
                            area.Angle = angle;
                        areas.Add(area);
                        continue;
                    }
                    if (pieces.Length >= 3 && pieces[0].Trim() == "arrow" && OmsiMarkingArrowInfo.ByKey(pieces[1].Trim()) is OmsiMarkingArrowInfo kind)
                    {
                        var lane = pieces[2].Split('~');
                        var from = markingAnchors.Find(candidate => candidate.Key == lane[0].Trim());
                        var to = lane.Length == 2 ? markingAnchors.Find(candidate => candidate.Key == lane[1].Trim()) : null;
                        if (from == null || to == null)
                            continue;
                        var arrow = new OmsiMarkingArrow { From = from.Key, To = to.Key, Kind = kind.Kind, Outward = !markingFrame.RunsIn(from, to) };
                        if (pieces.Length > 3 && double.TryParse(pieces[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var distance))
                            arrow.Distance = distance;
                        arrows.Add(arrow);
                        continue;
                    }
                    var ends = pieces[0].Split('-');
                    if (ends.Length != 2)
                        continue;
                    var style = pieces.Length > 1 ? OmsiMarkingStyleInfo.ByKey(pieces[1]) : null;
                    lines.Add(new OmsiMarkingLine { From = ends[0].Trim(), To = ends[1].Trim(), Style = style?.Style ?? markingOptions.Style });
                }
                ApplyMarkingSet(work, pointsSet + pointsMoved + pointsDeleted > 0
                    ? Loc.T("markings.done.cli_points", ("lines", lines.Count - markingSet.Lines.Count), ("areas", areas.Count - markingSet.Areas.Count),
                        ("arrows", arrows.Count - markingSet.Arrows.Count), ("set", pointsSet), ("moved", pointsMoved), ("deleted", pointsDeleted))
                    : Loc.T("markings.done.cli", ("lines", lines.Count - markingSet.Lines.Count), ("areas", areas.Count - markingSet.Areas.Count),
                        ("arrows", arrows.Count - markingSet.Arrows.Count)));
            }
            // Then the menu as a click would leave it: "choose:key" picks a marking, "select:line|area|arrow:n" selects one.
            foreach (var part in argument.Split(','))
            {
                var pieces = part.Trim().Split(':');
                if (pieces.Length == 2 && pieces[0] == "choose")
                {
                    if (OmsiMarkingStyleInfo.ByKey(pieces[1]) is OmsiMarkingStyleInfo style)
                        markingOptions.ChooseStyle(style.Style);
                    else if (OmsiMarkingFillInfo.ByKey(pieces[1]) is OmsiMarkingFillInfo fill)
                        markingOptions.ChooseFill(fill.Fill);
                    else if (OmsiMarkingArrowInfo.ByKey(pieces[1]) is OmsiMarkingArrowInfo kind)
                        markingOptions.ChooseArrow(kind.Kind);
                }
                else if (pieces.Length == 3 && pieces[0] == "select" && markingSet != null && int.TryParse(pieces[2], out var index) && index >= 0)
                {
                    if (pieces[1] == "line" && index < markingSet.Lines.Count)
                    {
                        markingSelected = index;
                        markingOptions.ShowLine(markingSet.Lines[index], null, MarkingCurvatureApplies(markingSet.Lines[index]));
                    }
                    else if (pieces[1] == "area" && index < markingSet.Areas.Count)
                    {
                        markingArea = index;
                        markingOptions.ShowArea(markingSet.Areas[index]);
                    }
                    else if (pieces[1] == "arrow" && index < markingSet.Arrows.Count)
                        SelectMarkingArrow(index);
                    else if (pieces[1] == "point" && index < markingSet.Points.Count)
                        SelectMarkingPoint(markingSet.Points[index].Key);
                    UpdateMarkingPreview();
                }
            }
            Debug.Log("Markings: " + statusLabel?.text);
        }

        /// <summary>Esc with the markings tool: lets go of the anchor or the area begun, then of the selected line or area, then leaves the tool.</summary>
        private void EscapeMarking()
        {
            if (markingFrom >= 0 || markingSelected >= 0 || markingCorners.Count > 0 || markingArea >= 0 || markingArrow >= 0 || markingPointKey != null)
            {
                markingPointKey = null;
                markingFrom = -1;
                markingSelected = -1;
                markingPiece = -1;
                markingCorners.Clear();
                markingArea = -1;
                markingArrow = -1;
                markingOptions.ShowLine(null, null);
                UpdateMarkingPreview();
                SetStatusT("markings.status.follow");
            }
            else
                SetTool(EditorTool.Drag);
        }
    }
}
