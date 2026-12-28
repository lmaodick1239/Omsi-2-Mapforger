using System;
using System.Collections.Generic;
using System.IO;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Rewrite road types (ADR 101, addendum): writes every road type this project made with MapWorks anew from the description in its own
    /// file, with the writer as it is now, and lets the roads that use them follow as Update all does (junctions made again, rows laid
    /// anew). It is one undo step; a road type the writer would write byte for byte as it is stays untouched, and one that fails is told
    /// with its reason while the others go on. A road type without the description line of MapWorks is never read or written.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private ModalDialog rewriteDialog;
        private Label rewriteText;

        /// <summary>
        /// Asks before the rewrite of the project's road types, naming how many there are and how many roads of the map use them. The
        /// menu entry and the button of the road type window both come here.
        /// </summary>
        private void RequestRewriteRoadTypes()
        {
            if (currentSummary == null || session == null)
                return;
            if (!CanEdit)
            {
                SetStatus(ReadOnlyMessage("readonly.action.change_road_types"));
                return;
            }
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            List<string> types;
            try
            {
                types = OmsiRoadTypeStore.ProjectRoadTypes(root, currentProjectName);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogException(exception);
                SetStatusT("roadbuilder.rewrite.failed", ("reason", exception.Message));
                return;
            }
            if (types.Count == 0)
            {
                SetStatusT("roadbuilder.rewrite.none");
                return;
            }
            var roads = 0;
            foreach (var type in types)
            {
                var usage = OmsiRoadTypeUsage.Of(currentSummary, root, type);
                roads += usage.Pieces + usage.JunctionCount;
            }
            EnsureRewriteDialog();
            rewriteText.text = Loc.T("roadbuilder.rewrite.text", ("types", types.Count), ("roads", roads));
            rewriteDialog.Show();
        }

        private void EnsureRewriteDialog()
        {
            if (rewriteDialog != null)
                return;
            rewriteDialog = NewDialog(new DialogOptions
            {
                Name = "rewrite-road-types-dialog",
                TitleKey = "roadbuilder.rewrite.title",
                Width = DialogWidth.Narrow,
                BodyScrolls = false,
                Buttons = new[]
                {
                    new DialogButton { TextKey = "roadbuilder.window.notice.cancel", Role = DialogButtonRole.Cancel },
                    new DialogButton { TextKey = "roadbuilder.rewrite.ok", Role = DialogButtonRole.Primary, Clicked = () => RewriteRoadTypes(), Name = "rewrite-road-types-ok" }
                }
            });
            rewriteText = new Label();
            rewriteText.AddToClassList("popup-description");
            rewriteDialog.Body.Add(rewriteText);
        }

        /// <summary>
        /// Writes the project's road types anew. Each one that changes is written and its roads follow before the next is looked at; all of
        /// it is pushed as one undo step. Returns what was done (also in the status line and the log); null when nothing could be started.
        /// </summary>
        private OmsiRoadTypeRewriteReport RewriteRoadTypes()
        {
            if (currentSummary == null || session == null)
                return null;
            if (!CanEdit)
            {
                SetStatus(ReadOnlyMessage("readonly.action.change_road_types"));
                return null;
            }
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var report = new OmsiRoadTypeRewriteReport();
            var parts = new List<ObjectEditStep>();
            List<string> types;
            try
            {
                types = OmsiRoadTypeStore.ProjectRoadTypes(root, currentProjectName);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogException(exception);
                SetStatusT("roadbuilder.rewrite.failed", ("reason", exception.Message));
                return null;
            }
            foreach (var path in types)
            {
                var name = Path.GetFileNameWithoutExtension(path);
                OmsiRoadTypeRewrite rewrite;
                try
                {
                    rewrite = OmsiRoadTypeStore.PrepareRewrite(root, path);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException || exception is InvalidDataException)
                {
                    Debug.LogException(exception);
                    report.Failed.Add(new KeyValuePair<string, string>(name, TrimReason(exception.Message)));
                    continue;
                }
                if (rewrite.IsUnchanged)
                {
                    report.Unchanged.Add(name);
                    continue;
                }
                var usage = OmsiRoadTypeUsage.Of(currentSummary, root, path);
                var replacement = ReplaceRoadTypeParts(path, rewrite.Type, rewrite.Apply, out var failure);
                if (replacement == null)
                {
                    Debug.LogException(failure ?? new InvalidOperationException(path + " gave no change."));
                    report.Failed.Add(new KeyValuePair<string, string>(name, TrimReason(failure?.Message)));
                    continue;
                }
                parts.AddRange(replacement.Parts);
                report.Rewritten.Add(name);
                report.RoadsUpdated += usage.Pieces + usage.JunctionCount;
                CheckRoadDraftStale(path);
            }
            if (parts.Count > 0)
            {
                PushHistory(new ObjectEditStep { Group = parts, Description = Loc.T("roadbuilder.rewrite.step", ("count", report.Rewritten.Count)) });
                StartInstallationScan(true);
                RefreshAfterChange(null);
            }
            var failed = new List<string>();
            foreach (var pair in report.Failed)
                failed.Add(pair.Key + " (" + pair.Value + ")");
            SetStatus(Loc.T("roadbuilder.rewrite.status", ("rewritten", report.Rewritten.Count), ("roads", report.RoadsUpdated), ("unchanged", report.Unchanged.Count),
                ("hasFailed", failed.Count > 0 ? "yes" : "no"), ("failed", string.Join(", ", failed))));
            Debug.Log("Road builder: " + report.Describe() + (failed.Count > 0 ? " [" + string.Join(", ", failed) + "]" : string.Empty));
            return report;
        }

        /// <summary>
        /// Command line <c>-rewriteRoadTypes [confirm]</c>: opens the question as the menu entry does; with <c>confirm</c> it is answered
        /// with Rewrite, as a click would. <c>-undo [n]</c> after it undoes steps, as Ctrl+Z does.
        /// </summary>
        private void RunRewriteRoadTypesArgument(bool confirm, int undoCount)
        {
            if (!confirm)
            {
                RequestRewriteRoadTypes();
                return;
            }
            RequestRewriteRoadTypes();
            if (rewriteDialog != null && rewriteDialog.IsShown)
            {
                rewriteDialog.Hide();
                RewriteRoadTypes();
            }
            for (var undo = 0; undo < undoCount; undo++)
            {
                StepHistory(undoSteps, redoSteps, true);
                Debug.Log("Undo: " + statusLabel?.text);
            }
        }
    }
}
