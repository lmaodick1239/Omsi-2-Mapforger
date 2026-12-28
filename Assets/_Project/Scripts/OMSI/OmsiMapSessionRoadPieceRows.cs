using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    public sealed partial class OmsiMapSession
    {
        /// <summary>What inserting a road piece does to the rows of objects along the road (ADR 106, M1.8b, point 4).</summary>
        private sealed class RowCut
        {
            public readonly List<RowEdit> Edits = new List<RowEdit>();

            /// <summary>Objects that go: those within the piece, and those a row cannot carry on past it.</summary>
            public int Dropped;
        }

        /// <summary>One row record the piece cuts: it ends before the piece or goes, and its part after the piece moves to the road there.</summary>
        private sealed class RowEdit
        {
            public OmsiTileSummary Tile;
            public OmsiSplineAttachmentRecord Row;

            /// <summary>True when the record goes; otherwise it keeps its objects before the piece and ends there with <see cref="Range"/>.</summary>
            public bool Remove;

            public double Range;

            /// <summary>Objects after the piece that a new record on the road after it lays, the first of them this far along the chain, over this range.</summary>
            public int MoveCount;

            public double MoveFrom;
            public double MoveRange;

            /// <summary>The record as it was, taken when the cut is applied, for the new record after the piece.</summary>
            public string Name;

            public List<string> Fields;
        }

        /// <summary>
        /// Which rows along a chain a piece from <paramref name="from"/> to <paramref name="to"/> cuts, and how (ADR 106, M1.8b): objects before
        /// the piece stay on the record, which then ends before it; objects within the piece go; objects after it move to a new record on the road
        /// after the piece, at the same place. A row that runs against the chain keeps its objects up to the piece; those past it go. Nothing
        /// is written here.
        /// </summary>
        private static RowCut PlanRowCut(OmsiMapSummary summary, OmsiSplineChain chain, double from, double to)
        {
            const double tolerance = 1e-3;
            var cut = new RowCut();
            var segments = new Dictionary<int, OmsiSplineChain.Segment>();
            foreach (var segment in chain.Segments)
                segments[segment.Spline.Id] = segment;
            var layout = new OmsiSplineAttachmentLayout(summary);
            foreach (var tile in summary.Tiles)
                foreach (var row in tile.SplineAttachments)
                {
                    if (row.SplineIndex < 0 || row.SplineIndex >= tile.Splines.Count || !segments.TryGetValue(tile.Splines[row.SplineIndex].Id, out var home))
                        continue;
                    // A row runs along the chain from its spline's start; it can reach the piece only from that side.
                    var forward = !home.Reversed;
                    if (forward ? home.Start >= to - tolerance : home.End <= from + tolerance)
                        continue;
                    var placed = layout.Place(tile, row);
                    if (placed.Count == 0)
                        continue;

                    var lead = new List<OmsiPlacedAttachment>();
                    var trail = new List<OmsiPlacedAttachment>();
                    var trailDistance = 0.0;
                    var inside = 0;
                    var past = false;
                    foreach (var item in placed)
                    {
                        var known = segments.TryGetValue(item.Spline.Id, out var on);
                        var distance = known ? on.Start + (on.Reversed ? on.Spline.LengthMeters - item.AlongSpline : item.AlongSpline) : double.NaN;
                        var near = known && (forward ? distance < from - tolerance : distance > to + tolerance);
                        var far = known && (forward ? distance > to + tolerance : distance < from - tolerance);
                        if (!past && (near || !known))
                        {
                            lead.Add(item);
                            continue;
                        }
                        past = true;
                        if (far)
                        {
                            if (trail.Count == 0)
                                trailDistance = distance;
                            trail.Add(item);
                        }
                        else
                            inside++;
                    }
                    if (lead.Count == placed.Count)
                        continue;

                    // The record's spline stays where it starts before the piece; one that starts within it, or just before it, goes with the cut.
                    var stays = !forward || home.Start < from - OmsiRoadPlanner.MinimumLength || home.End <= from + tolerance;
                    var single = !(row.Interval > 0.0);
                    var edit = new RowEdit { Tile = tile, Row = row, Remove = !stays || lead.Count == 0 };
                    if (edit.Remove)
                        cut.Dropped += stays ? 0 : lead.Count;
                    else
                        edit.Range = single ? row.Range : lead[lead.Count - 1].Number * row.Interval;
                    cut.Dropped += inside;
                    if (trail.Count > 0)
                    {
                        if (forward)
                        {
                            edit.MoveCount = trail.Count;
                            edit.MoveFrom = trailDistance;
                            edit.MoveRange = single ? row.Range : (trail[trail.Count - 1].Number - trail[0].Number) * row.Interval;
                        }
                        else
                            cut.Dropped += trail.Count;
                    }
                    cut.Edits.Add(edit);
                }
            return cut;
        }

        /// <summary>
        /// What names a row the piece would cut and so stops the insertion (hard rule 4): an object attached to the row, or a continuation of
        /// it (<c>[splineAttachement_repeater]</c>) that is not itself cut. Removing the row or ending it before the piece would leave those
        /// pointing at nothing or at a shorter row, and the part after the piece gets a new ID they do not follow.
        /// </summary>
        private static List<OmsiReference> RowCutBlockers(RowCut cut, OmsiReferenceIndex references)
        {
            var blockers = new List<OmsiReference>();
            var seen = new HashSet<int>();
            foreach (var edit in cut.Edits)
            {
                if (!seen.Add(edit.Row.Id))
                    continue;
                var cutRepeaters = cut.Edits.FindAll(other => other.Row.Id == edit.Row.Id && other.Row.IsRepeater).Count;
                var repeaters = new List<OmsiReference>();
                foreach (var reference in references.To(edit.Row.Id))
                {
                    if (reference.Kind == "attached object parent")
                        blockers.Add(reference);
                    else if (reference.Kind == "repeater of attachment")
                        repeaters.Add(reference);
                }
                if (repeaters.Count > cutRepeaters)
                    blockers.AddRange(repeaters);
            }
            return blockers;
        }

        /// <summary>Ends or removes the rows the piece cuts, as one step added to <paramref name="steps"/>; nothing when no row is cut.</summary>
        private void ApplyRowCut(OmsiMapSummary summary, RowCut cut, List<object> steps)
        {
            if (cut.Edits.Count == 0)
                return;
            var files = new EditedFiles(RequireWorkspace());
            var change = new OmsiSplineChange(OmsiSplineChangeKind.ChainOffsets);
            foreach (var edit in cut.Edits)
            {
                var file = files.Tile(edit.Tile.FileName);
                OmsiSplineAttachmentView view = null;
                foreach (var candidate in OmsiTileRecords.Of<OmsiSplineAttachmentView>(file))
                    if (candidate.Id == edit.Row.Id && candidate.IsRepeater == edit.Row.IsRepeater && candidate.SplineIndex == edit.Row.SplineIndex)
                        view = candidate;
                if (view == null)
                    throw new InvalidOperationException("Row " + edit.Row.Id + " was not found in " + edit.Tile.FileName + ".");
                edit.Name = view.Record.Name;
                edit.Fields = FieldsOf(view.Record);
                if (edit.Remove)
                {
                    foreach (var record in OmsiTileEditing.WithModifiers(file, view.Record))
                        file.RemoveRecord(record);
                }
                else
                    view.Range = edit.Range;
                if (!change.Tiles.Contains(edit.Tile))
                    change.Tiles.Add(edit.Tile);
            }
            files.Collect(change.Files);
            if (change.Files.Count == 0)
                return;
            WriteFiles(change.Files, false);
            steps.Add(change);
            RefreshSplines(summary, change);
        }

        /// <summary>
        /// Lays the parts of the cut rows after the piece with new records on the road that starts at the piece's end (<paramref name="cutEnd"/>,
        /// <paramref name="cutDistance"/> along the chain), at the end of that road's tile with new IDs, each as far along it as its objects stood,
        /// as one step added to <paramref name="steps"/>. Returns the objects that could not be laid again (the road there is gone, or a record
        /// there no longer reaches them), which count as dropped.
        /// </summary>
        private int PlaceMovedRows(OmsiMapSummary summary, RowCut cut, OmsiMapPoint cutEnd, double cutDistance, List<object> steps)
        {
            var moves = cut.Edits.FindAll(edit => edit.MoveCount > 0);
            var expected = 0;
            foreach (var move in moves)
                expected += move.MoveCount;
            if (moves.Count == 0)
                return 0;
            var start = OmsiSplineEnd.FindFree(summary, cutEnd.X, cutEnd.Y, 0.05);
            if (start == null || start.AtEnd)
                return expected;
            var rear = start.Spline;
            var rearTile = start.Tile;
            var index = rearTile.Splines.IndexOf(rear);
            var offset = new OmsiSplineAttachmentLayout(summary).ChainOffsetOf(rearTile, rear);

            var workspace = RequireWorkspace();
            var files = new EditedFiles(workspace);
            var file = files.Tile(rearTile.FileName);
            if (file.Version >= 0 && file.Version < 9)
                return expected;
            var config = files.Config(GlobalConfigFileName);
            ids = ids ?? OmsiIdAllocator.ForMap(workspace, GlobalConfigFileName);
            var made = new List<KeyValuePair<int, int>>();
            foreach (var move in moves)
            {
                var fields = new List<string>(move.Fields);
                var name = move.Name;
                if (move.Row.IsRepeater)
                {
                    // A continuation becomes a row of its own: without the master's tile and first object number.
                    fields.RemoveRange(1, 2);
                    name = "splineAttachement";
                }
                var record = file.CreateRecord(name, fields);
                file.InsertRecord(file.Records.Count, record);
                var view = (OmsiSplineAttachmentView)OmsiTileRecords.Create(file, record);
                var id = ids.Allocate();
                view.Id = id;
                view.SplineIndex = index;
                view.StartDistance = offset + move.MoveFrom - cutDistance;
                view.Range = move.MoveRange;
                made.Add(new KeyValuePair<int, int>(id, move.MoveCount));
            }
            ids.ApplyTo(config);
            var change = new OmsiSplineChange(OmsiSplineChangeKind.ChainOffsets);
            change.Tiles.Add(rearTile);
            files.Collect(change.Files);
            WriteFiles(change.Files, false);
            steps.Add(change);
            RefreshSplines(summary, change);
            summary.NextIdCode = ids.NextFreeId;
            foreach (var pair in made)
                summary.HighestBaseTileId = Math.Max(summary.HighestBaseTileId, pair.Key);

            var layout = new OmsiSplineAttachmentLayout(summary);
            var missing = 0;
            foreach (var pair in made)
            {
                var row = rearTile.SplineAttachments.Find(candidate => candidate.Id == pair.Key && !candidate.IsRepeater);
                var laid = row == null ? 0 : layout.Place(rearTile, row).Count;
                missing += Math.Max(0, pair.Value - laid);
            }
            return missing;
        }
    }
}
