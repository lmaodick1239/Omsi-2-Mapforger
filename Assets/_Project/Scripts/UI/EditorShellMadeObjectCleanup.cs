using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// After an export: the old versions of made objects (junctions, road pieces; ADR 026) that no file of the project, no map of the
    /// installation, no export and not the undo history names are offered for deletion in a dialog (ADR 036, addendum of 15 December
    /// 2026). Nothing is deleted without the person pressing Delete; Keep and Esc leave everything as it is.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        // How many folders the dialog lists by name; the rest is counted.
        private const int CleanupFoldersListed = 8;

        private ModalDialog madeCleanupDialog;
        private Label madeCleanupSummary;
        private Label madeCleanupList;
        private OmsiMadeObjectCleanup madeCleanupOffer;
        private Task madeCleanupTask;

        // -exportCleanup show|delete|keep: what a check run does with the offer; null leaves it to the person.
        private string exportCleanupAnswer;

        /// <summary>
        /// Counts every change of the undo history: a step pushed (also when the oldest one falls out of a full history), undone, redone,
        /// replaced, or the history cleared when a map or project is opened, a chrono view changes or a failed step is rolled back. Counts of
        /// the lists alone stay the same when a full history takes a new step.
        /// </summary>
        private long historyVersion;

        /// <summary>Looks in the background for old made objects nothing names and shows the offer when there are some.</summary>
        private void StartMadeObjectCleanupOffer(string exportFolder)
        {
            if (session == null || currentSummary == null || madeCleanupTask != null || madeCleanupOffer != null)
                return;
            var summary = baseSummary ?? currentSummary;
            var installationRoot = OmsiObjectOutlineCatalog.InstallationRootOfMap(summary.RootPath);
            var projectName = currentProjectName;
            var workspaceFolder = session.Workspace?.WorkspacePath;
            var keep = MadeObjectsKeptByCleanup();
            // What the person did meanwhile decides whether the offer still holds: a new step may name an older version again.
            var stamp = CleanupStamp();
            var answer = exportCleanupAnswer;
            var scanning = session;
            var task = Task.Run(() =>
            {
                var prepared = OmsiMadeObjectCleanup.Prepare(installationRoot, projectName, workspaceFolder, keep,
                    CleanupExtraFolders(exportFolder, workspaceFolder), out var scanned);
                return (Offer: prepared, Scan: scanned);
            });
            madeCleanupTask = task;
            IVisualElementScheduledItem poll = null;
            poll = rootElement.schedule.Execute(() =>
            {
                if (!task.IsCompleted)
                    return;
                poll.Pause();
                madeCleanupTask = null;
                if (task.IsFaulted)
                {
                    var failure = task.Exception?.GetBaseException();
                    Debug.LogException(task.Exception);
                    SetStatusT("export.cleanup.status.scan_failed", ("reason", failure?.Message ?? string.Empty));
                    Debug.Log("Cleanup: scan failed: " + failure?.Message);
                    return;
                }
                var offer = task.Result.Offer;
                if (offer == null)
                {
                    // A tile file that could not be read keeps every folder; the reason goes to the log, the person sees no offer.
                    var scanned = task.Result.Scan;
                    if (scanned?.Unreadable != null)
                        Debug.LogWarning("Cleanup: nothing offered, every made object counts as used, as a tile file could not be read: " + scanned.Unreadable);
                    else
                        Debug.Log("Cleanup: nothing unused (" + (scanned?.Objects.Count ?? 0) + " made objects, " + (scanned?.ScannedFiles ?? 0) + " tile files read)");
                    return;
                }
                if (!ReferenceEquals(scanning, session) || CleanupStamp() != stamp)
                {
                    Debug.Log("Cleanup: not offered, the project changed while it was looked at");
                    return;
                }
                ShowMadeObjectCleanup(offer, answer);
            }).Every(100);
        }

        private string CleanupStamp()
        {
            return historyVersion + "|" + placementAsset;
        }

        /// <summary>
        /// What the cleanup must keep: what the session could still bring back (<see cref="MadeObjectsStillNeeded"/>) and every object of
        /// the map as stored and as shown. Everything is taken now, on the main thread; only the texts of tile files held by steps are
        /// decoded later, while the scan reads them.
        /// </summary>
        private IEnumerable<string> MadeObjectsKeptByCleanup()
        {
            var parts = new List<IEnumerable<string>> { MadeObjectsStillNeeded() };
            var paths = new List<string>();
            var summary = baseSummary ?? currentSummary;
            if (summary != null)
                AddObjectPaths(summary, paths);
            if (currentSummary != null && !ReferenceEquals(summary, currentSummary))
                AddObjectPaths(currentSummary, paths);
            parts.Add(paths);
            return FlattenKept(parts);
        }

        private static void AddObjectPaths(OmsiMapSummary summary, List<string> keep)
        {
            foreach (var tile in summary.Tiles)
            {
                foreach (var item in tile.Objects)
                    keep.Add(item.AssetPath);
                foreach (var attached in tile.AttachedObjects)
                    keep.Add(attached.AssetPath);
                foreach (var row in tile.SplineAttachments)
                    keep.Add(row.AssetPath);
            }
        }

        /// <summary>
        /// Folders of tile files besides the installation's maps and the project's workspace that may name an object: the export, the
        /// workspaces of other projects next to this one and of the projects MapWorks keeps for its own maps, which may share the
        /// project's name and so its objects.
        /// </summary>
        private static List<string> CleanupExtraFolders(string exportFolder, string workspaceFolder)
        {
            var folders = new List<string>();
            if (!string.IsNullOrWhiteSpace(exportFolder))
                folders.Add(exportFolder);
            var parents = new List<string> { OwnProjectsFolder() };
            if (!string.IsNullOrWhiteSpace(workspaceFolder))
                parents.Add(Path.GetDirectoryName(Path.GetFullPath(workspaceFolder)));
            foreach (var parent in parents)
            {
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                    continue;
                try
                {
                    folders.AddRange(Directory.GetDirectories(parent, "*.workspace"));
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    // A folder that cannot be listed may hold a project that names anything: nothing is offered then.
                    throw new IOException("The projects in " + parent + " could not be listed, so nothing is offered for deletion: " + exception.Message, exception);
                }
            }
            return folders;
        }

        private void ShowMadeObjectCleanup(OmsiMadeObjectCleanup offer, string answer)
        {
            if (madeCleanupDialog == null)
            {
                madeCleanupDialog = NewDialog(new DialogOptions
                {
                    Name = "made-cleanup-dialog",
                    TitleKey = "export.cleanup.title",
                    Width = DialogWidth.Standard,
                    Buttons = new[]
                    {
                        new DialogButton { TextKey = "export.cleanup.keep", Role = DialogButtonRole.Cancel, Name = "made-cleanup-keep-button", Clicked = KeepMadeObjects },
                        new DialogButton { TextKey = "export.cleanup.delete", Role = DialogButtonRole.Danger, Name = "made-cleanup-delete-button", Clicked = DeleteOfferedMadeObjects }
                    }
                });
                madeCleanupSummary = new Label { name = "made-cleanup-summary" };
                madeCleanupSummary.AddToClassList("popup-description");
                madeCleanupList = new Label { name = "made-cleanup-list" };
                madeCleanupList.AddToClassList("popup-description");
                madeCleanupDialog.Body.Add(madeCleanupSummary);
                madeCleanupDialog.Body.Add(madeCleanupList);
            }
            madeCleanupOffer = offer;
            var scan = offer.Scan;
            var unused = scan.Unused;
            LocBindings.Text(madeCleanupSummary, "export.cleanup.text",
                ("count", unused.Count),
                ("folder", OmsiGeneratedObjectStore.Folder + "\\" + Path.GetFileName(scan.ProjectFolder)),
                ("size", Megabytes(scan.UnusedBytes)),
                ("freed", Megabytes(scan.UnusedFreedBytes)));
            var lines = new List<string>();
            for (var index = 0; index < unused.Count && index < CleanupFoldersListed; index++)
                lines.Add(Loc.T("mapcheck.made.finding", ("name", unused[index].Name), ("size", Megabytes(unused[index].Bytes))));
            if (unused.Count > CleanupFoldersListed)
                lines.Add(Loc.T("export.cleanup.more", ("count", unused.Count - CleanupFoldersListed)));
            madeCleanupList.text = string.Join("\n", lines);
            Debug.Log("Cleanup: offered " + unused.Count + " folders, " + scan.UnusedBytes + " bytes, up to " + scan.UnusedFreedBytes + " bytes freed");
            madeCleanupDialog.Show();
            if (answer == "delete" || answer == "keep")
            {
                var wanted = answer == "delete" ? "made-cleanup-delete-button" : "made-cleanup-keep-button";
                foreach (var button in madeCleanupDialog.Buttons)
                    if (button.name == wanted)
                    {
                        Debug.Log("Cleanup: answer " + answer);
                        madeCleanupDialog.Press(button);
                        break;
                    }
            }
        }

        /// <summary>
        /// Right before made objects are deleted, after an export or from the map check: steps done since the scan may name an older version
        /// again, and the stamp alone cannot see a step that replaced another in place. <paramref name="keepAlso"/> takes what the session
        /// holds now and returns the names of the folders it took out of the unused ones, which go to the log. Null when that failed, as
        /// working out the space again can meet a file that cannot be read: the reason is in the status line and the log, and nothing may be
        /// deleted then.
        /// </summary>
        private List<string> KeepMadeObjectsNamedAgain(Func<IEnumerable<string>, List<string>> keepAlso)
        {
            try
            {
                var kept = keepAlso(MadeObjectsKeptByCleanup());
                if (kept.Count > 0)
                    Debug.Log("Cleanup: kept " + kept.Count + " folders named again since the scan: " + string.Join(", ", kept));
                return kept;
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogException(exception);
                SetStatusT("made.status.failed", ("reason", exception.Message));
                return null;
            }
        }

        /// <summary>Keep, Esc and a closed dialog all end here: nothing is deleted.</summary>
        private void KeepMadeObjects()
        {
            madeCleanupOffer = null;
            Debug.Log("Cleanup: kept");
        }

        /// <summary>The Delete button, the only way old made objects are deleted after an export.</summary>
        private void DeleteOfferedMadeObjects()
        {
            var offer = madeCleanupOffer;
            madeCleanupOffer = null;
            if (offer == null || offer.Done)
                return;
            if (KeepMadeObjectsNamedAgain(offer.KeepAlso) == null)
                return;
            var problems = new List<string>();
            List<string> deleted;
            try
            {
                deleted = offer.Delete(problems);
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogException(exception);
                SetStatusT("made.status.failed", ("reason", exception.Message));
                return;
            }
            if (deleted.Count > 0)
            {
                // Their paths may sit in caches; the names are never given to a new object while the editor runs (ADR 036).
                ForgetMadeObjectCaches();
                if (madeObjects != null && string.Equals(madeObjects.ProjectFolder, offer.Scan.ProjectFolder, StringComparison.OrdinalIgnoreCase))
                    madeObjects.Objects.RemoveAll(item => deleted.Contains(item.Name));
                StartInstallationScan(true);
            }
            foreach (var problem in problems)
                Debug.LogWarning("Cleanup: " + problem);
            Debug.Log("Cleanup: deleted " + deleted.Count + " folders, " + problems.Count + " problems");
            var freed = 0L;
            foreach (var item in offer.Scan.Unused)
                if (deleted.Contains(item.Name))
                    freed += item.FreedBytes;
            SetStatusT("export.cleanup.status.deleted", ("count", deleted.Count), ("freed", Megabytes(freed)),
                ("hasProblem", problems.Count > 0 ? "yes" : "no"), ("problem", problems.Count > 0 ? problems[0] : string.Empty));
        }
    }
}
