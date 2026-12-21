using System;
using System.Collections.Generic;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>What reshaping a placed road piece did (ADR 106, G1), step by step in order, for one undo step; or what stopped it (nothing changed then).</summary>
    public sealed class OmsiRoadPieceReshapeResult
    {
        internal OmsiRoadPieceReshapeResult()
        {
        }

        /// <summary>
        /// The piece's new object file (<see cref="Change"/>), then the cut of the side road and the piece leading it to the new port, each an
        /// <see cref="OmsiObjectChange"/> or an <see cref="OmsiSplineChange"/>; undo them in reverse order, as one step. Empty when stopped.
        /// </summary>
        public IReadOnlyList<object> Steps { get; internal set; } = new object[0];

        /// <summary>The step that gives the piece its new object file and renumbers rules, tracks and station links; null when stopped.</summary>
        public OmsiObjectChange Change { get; internal set; }

        /// <summary>The piece of road from the cut to the new port; null without a side road on the port or when stopped.</summary>
        public OmsiSplineChange SideRoad { get; internal set; }

        public string AssetPath { get; internal set; }

        /// <summary>What was written for the reshaped piece (its .sco's bytes, how long each part took); null when stopped before.</summary>
        public OmsiGeneratedObjectWrite Written { get; internal set; }

        /// <summary>True when the plan keeps the piece as it is: nothing was done and nothing is wrong.</summary>
        public bool IsUnchanged { get; internal set; }

        /// <summary>Why nothing changed, such as a plan with a problem, a chrono variant or a piece or side road changed since it was prepared; null otherwise (English).</summary>
        public string Problem { get; internal set; }

        /// <summary>Rules, tracks or station links on paths the reshaped piece no longer has (English); nothing changed then.</summary>
        public List<string> Blockers { get; } = new List<string>();

        /// <summary>What names the part of the side road that would be cut away, such as a row along it or a timetable trip; nothing changed then.</summary>
        public IReadOnlyList<OmsiReference> References { get; internal set; } = new OmsiReference[0];

        /// <summary>The plan's findings, rules moved or removed with their paths, and similar notes.</summary>
        public List<string> Warnings { get; } = new List<string>();

        public bool Succeeded => Change != null;
    }

    public sealed partial class OmsiMapSession
    {
        /// <summary>
        /// Puts a reshaped road piece in place (ADR 106, G1: a new angle of its mouth; G2: a new station, <see cref="OmsiRoadPieceReshape.Plan"/>)
        /// as one undo step: writes the piece's new object file, gives the placed object that file with its rules, tracks and station links
        /// renumbered as <see cref="RebuildRoadPiece"/> does, and leads the side road on the old port to the new one as the arm handles of a star
        /// junction do (<see cref="RebuildJunction"/>): it is cut far enough beyond the new port, the part before the cut goes, and a short piece
        /// of its profile closes the gap without a kink. A new angle leaves the object where it stands; a new station moves and turns it along
        /// the main road in the same object step (<see cref="OmsiRoadPieceReshapePlan.ObjectMoves"/>, entry points on it following), in its tile.
        /// The terrain is fitted afterwards as for any changed junction (<see cref="RefitTerrainAtJunctions"/>). Every check runs before anything is written; when one
        /// fails, nothing changes and <see cref="OmsiRoadPieceReshapeResult.Problem"/>, <see cref="OmsiRoadPieceReshapeResult.Blockers"/> or
        /// <see cref="OmsiRoadPieceReshapeResult.References"/> says why. When a step fails while writing, the steps before it are taken back,
        /// the folder written for the piece is removed, and the failure is thrown.
        /// </summary>
        /// <param name="prepared">The piece as prepared (<see cref="OmsiRoadPieceReshape.Prepare"/>), from the summary given.</param>
        /// <param name="plan">A full plan of <paramref name="prepared"/> (<see cref="OmsiRoadPieceReshape.Plan"/>), not a preview.</param>
        public OmsiRoadPieceReshapeResult ReshapeRoadPiece(OmsiMapSummary summary, OmsiRoadPieceReshape prepared, OmsiRoadPieceReshapePlan plan, string projectName)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (prepared == null)
                throw new ArgumentNullException(nameof(prepared));
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));
            if (!ReferenceEquals(plan.Source, prepared))
                throw new ArgumentException("The plan was made for another preparation of the piece.", nameof(plan));
            if (plan.IsPreview)
                throw new ArgumentException("A preview cannot be put in place; plan the piece in full.", nameof(plan));
            RequireWorkspace();
            var result = new OmsiRoadPieceReshapeResult();
            result.Warnings.AddRange(plan.Warnings);
            if (plan.HasErrors)
            {
                result.Problem = plan.Problem;
                return result;
            }
            if (plan.IsUnchanged)
            {
                result.IsUnchanged = true;
                return result;
            }
            if (!plan.CanApply)
                throw new ArgumentException("The plan holds no piece to put in place.", nameof(plan));
            if (EditedVariant != null)
            {
                result.Problem = "Road pieces are not made again in a chrono variant.";
                return result;
            }

            // All checks first: the piece and its side road as prepared, the side road's cut, then every file naming the piece's paths.
            var tile = prepared.Tile;
            var piece = prepared.Piece;
            // A preparation is used once, and one made through PrepareRoadPieceReshape only while the workspace was not written since.
            if (!ReferenceEquals(prepared.Summary, summary) || !tile.Objects.Contains(piece) || !prepared.StillPlaced || prepared.IsSpent ||
                (prepared.WorkspaceWrites.HasValue && prepared.WorkspaceWrites.Value != Workspace.WriteCount))
            {
                result.Problem = "Road piece " + Int(piece.Id) + " changed since it was prepared; prepare it again.";
                return result;
            }
            var lead = plan.Lead;
            if (prepared.SideEnd != null)
            {
                var problem = CheckSideRoad(summary, prepared, lead, out var references);
                if (problem != null)
                {
                    result.Problem = problem;
                    return result;
                }
                if (references.Count > 0)
                {
                    result.References = references;
                    return result;
                }
            }
            var check = CheckPieceRebuild(tile, piece, plan.Model);
            result.Blockers.AddRange(check.Blockers);
            result.Warnings.AddRange(check.Warnings);
            if (result.Blockers.Count > 0)
                return result;
            var installation = InstallationRoot();
            if (installation == null)
            {
                result.Problem = "The OMSI installation that holds the map was not found; the piece cannot be written.";
                return result;
            }

            var steps = new List<object>();
            string assetPath = null;
            try
            {
                // On failure this removes the folder it wrote itself; nothing else is changed by then.
                var pose = plan.ObjectMoves
                    ? new[] { plan.LocalX, plan.LocalY, plan.Height, plan.HeadingDegrees, plan.PitchDegrees, plan.BankDegrees }
                    : null;
                var change = ApplyPieceRebuild(installation, projectName, tile, piece, plan.Model, check, out var written, pose);
                assetPath = written.AssetPath;
                steps.Add(change);
                ReshapeStepWritten?.Invoke(steps);
                if (lead != null)
                {
                    var blockers = LeadRoad(summary, lead, steps, out var sideRoad);
                    if (blockers != null)
                    {
                        // Checked above, so only a change between the check and the cut gets here. The refusal stands even when the new
                        // folder stays behind: nothing names it, and the clean-up on export offers it (ADR 106, M2).
                        Revert(summary, steps);
                        TryRemoveMadeFolder(installation, assetPath, result.Warnings);
                        result.References = blockers;
                        return result;
                    }
                    result.SideRoad = sideRoad;
                    ReshapeStepWritten?.Invoke(steps);
                }
                result.Steps = steps;
                result.Change = change;
                result.AssetPath = assetPath;
                result.Written = written;
                prepared.IsSpent = true;
                return result;
            }
            catch (Exception failure)
            {
                // The failure is thrown as it was; when taking back the steps before it fails too, both are reported together and the folder
                // stays, as the workspace may still name it. ApplyPieceRebuild removed its folder itself when it failed (assetPath is null then).
                RollBackAfter(failure, () => Revert(summary, steps));
                if (assetPath != null)
                {
                    try
                    {
                        OmsiGeneratedObjectStore.Remove(installation, assetPath);
                    }
                    catch (Exception removeFailure) when (removeFailure is IOException || removeFailure is UnauthorizedAccessException)
                    {
                        // The files are back as they were; only the unnamed folder stays behind.
                        throw new InvalidOperationException(failure.Message + " The folder made for the piece could not be removed: " + removeFailure.Message,
                            new AggregateException(failure, removeFailure));
                    }
                }
                throw;
            }
        }

        /// <summary>Called with the steps done so far after each step of <see cref="ReshapeRoadPiece"/> was written, for tests of a failure between them.</summary>
        internal Action<IReadOnlyList<object>> ReshapeStepWritten { get; set; }

        /// <summary>
        /// Prepares a placed road piece to be reshaped (<see cref="OmsiRoadPieceReshape.Prepare"/>) and binds it to the workspace as it is now:
        /// <see cref="ReshapeRoadPiece"/> refuses it once anything was saved, reverted, undone or redone since, so a preparation kept across a
        /// step or an undo cannot be put in place.
        /// </summary>
        public OmsiRoadPieceReshape PrepareRoadPieceReshape(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, Func<string, byte[]> readFile,
            string friendlyName = null)
        {
            var workspace = RequireWorkspace();
            var writes = workspace.WriteCount;
            var prepared = OmsiRoadPieceReshape.Prepare(summary, tile, piece, readFile, friendlyName);
            prepared.WorkspaceWrites = writes;
            return prepared;
        }

        /// <summary>Removes the folder written for a piece whose step was taken back; when it cannot be removed, says so in <paramref name="warnings"/>.</summary>
        private static void TryRemoveMadeFolder(string installation, string assetPath, List<string> warnings)
        {
            try
            {
                OmsiGeneratedObjectStore.Remove(installation, assetPath);
            }
            catch (Exception failure) when (failure is IOException || failure is UnauthorizedAccessException)
            {
                warnings.Add("The folder made for the piece could not be removed (" + failure.Message + "); nothing names it, and the clean-up on export offers it.");
            }
        }

        /// <summary>
        /// Whether the side road on a piece's port can be led to the new port as <paramref name="lead"/> plans: it must still be as prepared,
        /// belong to the base map, and its part to cut away may hold no road of the original map with terrain alignment. The references that
        /// stop the cut (rows along it, timetable trips, chrono selections and other records) come back in <paramref name="references"/>.
        /// Returns the problem, or null.
        /// </summary>
        private string CheckSideRoad(OmsiMapSummary summary, OmsiRoadPieceReshape prepared, OmsiJunctionRoadLead lead, out List<OmsiReference> references)
        {
            references = new List<OmsiReference>();
            var prior = prepared.SideSplineWhenPrepared;
            var current = Find(summary, prior.Id, out _);
            // The very record found when prepared, not one read anew since, with the same geometry and still free at the port.
            if (current == null || !ReferenceEquals(current, prepared.SideEnd.Spline) || !SameGeometry(current, prior) ||
                (prepared.SideEnd.AtEnd ? current.NextId : current.PreviousId) != 0)
                return "Road " + Int(prior.Id) + " on the port of road piece " + Int(prepared.Piece.Id) + " changed since the piece was prepared; prepare it again.";
            if (lead == null)
                return "The plan does not lead road " + Int(prior.Id) + " to the new port.";
            var chain = LeadCut(summary, lead, out var from, out var to);
            var affected = chain.Segments.FindAll(segment => segment.End > from && segment.Start < to);
            // Only a safeguard: ReshapeRoadPiece refuses while a chrono variant is edited, and only then are elements told apart by their origin.
            foreach (var segment in affected)
                if (OriginOf(segment.Spline) != null)
                    return "Road " + Int(segment.Spline.Id) + " comes from a chrono variant; it is not cut to lead it to the new port.";
            references = CutBlockers(affected, false, out var problem);
            return problem;
        }
    }
}
