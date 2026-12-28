using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// The road builder in the road tool (ADR 049): Tools > Road builder... opens it (greyed out without a map; New road type... in the road tool is gone since M7);
    /// saving writes the road type under Splines\Mapforge in the installation, adds it to the picker's My roads and
    /// chooses it, ready to build. The pencil on a road type of My roads opens it again (stage 3): saving then writes the
    /// same file anew, so every spline of it changes, and makes the junctions made with it again, as one undo step.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private RoadTypeWindow roadBuilder;

        // The question asked before the road type window closes, or another tool replaces it, with changes not saved (same rules as the signals window).
        private readonly SignalLeaveGuard roadGuard = new SignalLeaveGuard();

        // The map the draft of the road type window belongs to; another map starts a new draft.
        private string roadBuilderMap;

        // Road types made in this session, offered before the installation scan lists them.
        private readonly HashSet<string> madeRoadTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A road type being deleted once the search for maps and junctions naming it is done.
        private Task<string> roadTypeUsers;

        // A road type replacement batch running off the main thread, and its monotonic generation to drop stale completions.
        private Task<RoadTypeReplaceResult> roadTypeReplaceTask;
        private int roadTypeReplaceGeneration;
        private bool replacingRoadType;

        // While true, the object library stands in for the road builder to choose the object of a lane's row.
        private bool pickingRowObject;
        private VisualElement rowPickOptions;

        private void CreateRoadBuilder()
        {
            // The window floats over the map like the signals window: a child of the workspace, not of the row of the tool windows above the bar.
            roadBuilder = new RoadTypeWindow(() => RequestCloseRoadBuilder());
            roadBuilder.BottomInset = BottomBarLayout.DistanceAbove(bottomBarHeight, BottomBarLayout.ToolGap);
            roadBuilder.style.display = DisplayStyle.None;
            roadBuilder.CreateHandler = SaveRoadType;
            roadBuilder.ReplaceHandler = ReplaceRoadType;
            roadBuilder.RewriteAllRequested += RequestRewriteRoadTypes;
            roadBuilder.UsageProvider = RoadTypeUsage;
            roadBuilder.DeleteRequested += DeleteRoadType;
            roadBuilder.ReloadRequested += ReloadRoadType;
            roadBuilder.ChosenRoadResolver = ResolveChosenRoad;
            roadBuilder.ChosenRoadTaken += OnChosenRoadTaken;
            roadBuilder.RowObjectRequested += PickRowObject;
            roadBuilder.Changed += OnRoadDraftChanged;
            roadBuilder.PromptDiscard.clicked += () => AnswerRoadPrompt(SignalPromptChoice.Discard);
            roadBuilder.PromptKeep.clicked += () => AnswerRoadPrompt(SignalPromptChoice.KeepEditing);
            (objectsPanelHost.parent ?? objectsPanelHost).Add(roadBuilder);
            roadPanel.EditRoadTypeRequested += EditRoadType;
            // A click on another road in the list changes what Templates, From the chosen road offers.
            roadPanel.SettingsChanged += () => roadBuilder.SetChosenProfile(roadPanel.Profile);

            rowPickOptions = ToolCatalog.Options();
            var hint = LocBindings.NewLabel("roadbuilder.row.hint");
            hint.AddToClassList("panel-info");
            rowPickOptions.Add(hint);
            var back = LocBindings.WithTooltip(LocBindings.NewButton("roadbuilder.row.back", () => EndRowObjectPick(null)), "roadbuilder.row.back.tooltip");
            back.AddToClassList("map-control-button");
            rowPickOptions.Add(back);
        }

        /// <summary>Shows the object library in place of the road builder, to choose the object of the picked lane's row.</summary>
        private void PickRowObject()
        {
            if (replacingRoadType || objectsPanel == null || roadBuilder == null || roadBuilder.SelectedLane < 0 || currentSummary == null)
                return;
            UpdateObjectsCatalog();
            StartInstallationScan();
            pickingRowObject = true;
            objectsPanel.UseOptions(rowPickOptions, Loc.T("roadbuilder.row.panel", ("lane", roadBuilder.SelectedLane + 1)));
            objectsPanel.ShowState(OmsiObjectCategories.Name(OmsiObjectCategory.Trees), null, null);
            roadBuilder.style.display = DisplayStyle.None;
            UpdateRoadDock();
            // The road options and the road list would sit beside the library and squeeze it: only the library shows while a row's object is chosen.
            if (roadPanel != null)
                roadPanel.style.display = DisplayStyle.None;
            objectsPanel.style.display = DisplayStyle.Flex;
            SetStatusT("roadbuilder.status.pick_row", ("lane", roadBuilder.SelectedLane + 1));
        }

        /// <summary>Back from the object library to the road builder, with the object chosen for the lane's row, or none.</summary>
        private void EndRowObjectPick(string assetPath)
        {
            if (!pickingRowObject)
                return;
            pickingRowObject = false;
            objectsPanel.style.display = DisplayStyle.None;
            objectsPanel.UseOptions(null, null);
            if (roadPanel != null)
                roadPanel.style.display = DisplayStyle.Flex;
            roadBuilder.style.display = DisplayStyle.Flex;
            UpdateRoadDock();
            if (assetPath != null)
            {
                var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
                var turn = OmsiRoadLane.SuggestedRowTurn(new OmsiObjectOutlineCatalog(root).Get(assetPath));
                roadBuilder.SetRowObject(assetPath, turn);
                SetStatusT("roadbuilder.status.row_set", ("name", Path.GetFileNameWithoutExtension(assetPath)), ("lane", roadBuilder.SelectedLane + 1),
                    ("turned", turn != 0.0 ? "yes" : "no"), ("degrees", turn));
            }
            else
                SetStatusT("roadbuilder.status.no_object");
        }

        /// <summary>
        /// After a click of the road tool built or changed roads (ADR 049, stage 4): the rows of objects their road types
        /// ask for, along each stretch the click touched, from junction or free end to junction or free end, evenly with half
        /// a gap at each end. Rows of the road type's objects already there are taken away first, so a junction set into a road later
        /// leaves no objects in it and the gaps stay even. All goes into the click's undo step; a row that cannot be laid
        /// or taken away is left as it is and named.
        /// </summary>
        private void LayRoadTypeRows(ObjectEditStep step)
        {
            var touched = new HashSet<int>();
            CollectChangedSplines(step, touched);
            if (touched.Count == 0 || currentSummary == null)
                return;
            var failed = new List<string>();
            // A road in a chrono variant gets no rows: they would go into the base map's tile files. Its bus lanes keep their rules,
            // written into the variant's change list (ADR 066).
            var objects = 0;
            var changes = EditingVariant ? new List<OmsiAttachmentChange>() : RelayRows(touched, null, null, failed, out objects);
            var busRules = KeepBusLanes(touched, null, null);
            if (changes.Count > 0 || busRules != null)
            {
                var parts = new List<ObjectEditStep> { step };
                foreach (var change in changes)
                    parts.Add(new ObjectEditStep { AttachmentChange = change });
                if (busRules != null)
                    parts.Add(new ObjectEditStep { SplineChange = busRules });
                historyVersion++;
                undoSteps[undoSteps.Count - 1] = new ObjectEditStep
                {
                    Group = parts, Description = Loc.T(changes.Count > 0 ? "roadbuilder.step.with_rows" : "roadbuilder.step.with_bus", ("step", DescribeStep(step))) // i18n:keys
                };
                rowLayout = null;
                rowObjects = null;
                RefreshAfterChange(null);
            }
            if (objects > 0 || failed.Count > 0)
                SetStatus((statusLabel?.text ?? string.Empty) + (objects > 0 ? " " + Loc.T("roadbuilder.rows_laid", ("count", objects)) : string.Empty) +
                          (failed.Count > 0 ? " " + Loc.T("roadbuilder.rows_failed", ("list", string.Join(", ", failed))) : string.Empty));
        }

        /// <summary>
        /// Lays the rows of the road types along the stretches through the given splines anew (<see cref="TakeRows"/>, then
        /// <see cref="LayRows"/>). Returns the changes; rows not laid are named in <paramref name="failed"/>.
        /// </summary>
        private List<OmsiAttachmentChange> RelayRows(HashSet<int> touched, string previousPath, OmsiRoadType previous, List<string> failed, out int objects)
        {
            var kept = new HashSet<string>();
            var changes = TakeRows(touched, previousPath, previous, kept);
            changes.AddRange(LayRows(touched, kept, failed, out objects));
            return changes;
        }

        /// <summary>
        /// Takes away the rows along the stretches through the given splines whose object their road type uses, or used as
        /// <paramref name="previous"/>, the type <paramref name="previousPath"/> was before it was changed, so rows laid by
        /// older versions go too. Rows that must stay, as something names them, are put in <paramref name="kept"/>.
        /// </summary>
        private List<OmsiAttachmentChange> TakeRows(HashSet<int> touched, string previousPath, OmsiRoadType previous, HashSet<string> kept)
        {
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var loggedExceptions = new List<Exception>();
            var changes = TakeRows(currentSummary, session, root, touched, previousPath, previous, kept, loggedExceptions);
            foreach (var exception in loggedExceptions)
                Debug.LogException(exception);
            return changes;
        }

        private static List<OmsiAttachmentChange> TakeRows(OmsiMapSummary summary, OmsiMapSession targetSession, string root, HashSet<int> touched, string previousPath, OmsiRoadType previous, HashSet<string> kept, List<Exception> loggedExceptions)
        {
            var changes = new List<OmsiAttachmentChange>();
            foreach (var stretch in Stretches(summary, root, touched, previousPath, previous))
                foreach (var segment in stretch.Segments)
                    foreach (var record in new List<OmsiSplineAttachmentRecord>(segment.Tile.SplineAttachments))
                    {
                        if (record.IsRepeater || record.SplineIndex < 0 || record.SplineIndex >= segment.Tile.Splines.Count ||
                            !ReferenceEquals(segment.Tile.Splines[record.SplineIndex], segment.Spline))
                            continue;
                        var row = stretch.Type.Rows().Find(each => SameAsset(each.AssetPath, record.AssetPath)) ??
                                  stretch.Old.Find(each => SameAsset(each.AssetPath, record.AssetPath));
                        if (row == null)
                            continue;
                        try
                        {
                            var result = targetSession.DeleteAttachmentRow(summary, segment.Tile, record);
                            if (result.Succeeded)
                                changes.Add(result.Change);
                            else
                                kept.Add(row.AssetPath + "|" + row.X);
                        }
                        catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
                        {
                            loggedExceptions.Add(exception);
                            kept.Add(row.AssetPath + "|" + row.X);
                        }
                    }
            return changes;
        }

        /// <summary>Lays the rows the road types ask for along the stretches through the given splines, but none that had to stay.</summary>
        private List<OmsiAttachmentChange> LayRows(HashSet<int> touched, HashSet<string> kept, List<string> failed, out int objects)
        {
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var loggedExceptions = new List<Exception>();
            var changes = LayRows(currentSummary, session, root, touched, kept, failed, loggedExceptions, out objects);
            foreach (var exception in loggedExceptions)
                Debug.LogException(exception);
            return changes;
        }

        private static List<OmsiAttachmentChange> LayRows(OmsiMapSummary summary, OmsiMapSession targetSession, string root, HashSet<int> touched, HashSet<string> kept, List<string> failed, List<Exception> loggedExceptions, out int objects)
        {
            objects = 0;
            var changes = new List<OmsiAttachmentChange>();
            var layout = new OmsiSplineAttachmentLayout(summary);
            foreach (var stretch in Stretches(summary, root, touched, null, null))
                foreach (var row in stretch.Type.Rows())
                {
                    if (kept.Contains(row.AssetPath + "|" + row.X))
                    {
                        failed.Add(Loc.T("roadbuilder.rows_kept", ("name", Path.GetFileNameWithoutExtension(row.AssetPath))));
                        continue;
                    }
                    var length = stretch.To - stretch.From;
                    var count = length >= row.Interval ? (int)Math.Floor((length - row.Interval) / row.Interval + 1e-9) + 1 : 1;
                    var first = stretch.From + (length - (count - 1) * row.Interval) / 2.0;
                    var request = new OmsiAttachmentRowRequest
                    {
                        AssetPath = row.AssetPath, LateralOffset = row.X, Height = row.Height, HeadingDegrees = row.HeadingDegrees, Interval = row.Interval
                    };
                    var plan = OmsiAttachmentRows.Plan(summary, layout, stretch.Tile, stretch.Spline, request, first, first + (count - 1) * row.Interval);
                    if (plan.Problem != null)
                    {
                        failed.Add(Path.GetFileNameWithoutExtension(row.AssetPath) + " (" + plan.Problem + ")");
                        continue;
                    }
                    try
                    {
                        changes.Add(targetSession.AddAttachmentRow(summary, plan));
                        objects += plan.Objects.Count;
                    }
                    catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
                    {
                        loggedExceptions.Add(exception);
                        failed.Add(Path.GetFileNameWithoutExtension(row.AssetPath) + " (" + exception.Message + ")");
                    }
                }
            return changes;
        }

        /// <summary>
        /// The stretches through the given splines whose road type has rows, or had as <paramref name="previous"/>: each chain
        /// through such a spline over its splines of that type, from junction or free end to junction or free end.
        /// </summary>
        private static List<RowStretch> Stretches(OmsiMapSummary summary, string root, HashSet<int> touched, string previousPath, OmsiRoadType previous)
        {
            var types = new Dictionary<string, OmsiRoadType>(StringComparer.OrdinalIgnoreCase);
            OmsiRoadType TypeOf(string path)
            {
                path = path.Trim();
                if (types.TryGetValue(path, out var known))
                    return known;
                OmsiRoadType type = null;
                if (OmsiRoadTypeStore.IsMade(path))
                    try
                    {
                        var file = OmsiRelativePath.Resolve(root, path);
                        type = File.Exists(file) ? OmsiRoadTypeStore.Read(File.ReadAllBytes(file)) : null;
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                    {
                        type = null;
                    }
                types[path] = type;
                return type;
            }

            var layout = new OmsiSplineAttachmentLayout(summary);
            var stretches = new List<RowStretch>();
            var covered = new HashSet<OmsiSplineRecord>();
            foreach (var tile in summary.Tiles)
                foreach (var spline in tile.Splines)
                {
                    if (!touched.Contains(spline.Id) || covered.Contains(spline))
                        continue;
                    var before = previous != null && SameAsset(spline.AssetPath, previousPath) ? previous.Rows() : new List<OmsiRoadRow>();
                    if (!(TypeOf(spline.AssetPath)?.Rows().Count > 0) && before.Count == 0)
                        continue;
                    var stretch = new RowStretch { Tile = tile, Spline = spline, Type = TypeOf(spline.AssetPath) ?? new OmsiRoadType(), From = double.MaxValue, To = double.MinValue };
                    stretch.Old.AddRange(before);
                    foreach (var segment in layout.Chain(tile, spline))
                        if (SameAsset(segment.Spline.AssetPath, spline.AssetPath))
                        {
                            covered.Add(segment.Spline);
                            stretch.Segments.Add(segment);
                            stretch.From = Math.Min(stretch.From, segment.Begin);
                            stretch.To = Math.Max(stretch.To, segment.End);
                        }
                    stretches.Add(stretch);
                }
            return stretches;
        }

        /// <summary>
        /// Keeps the bus lanes of the road types of the given splines for buses (stage 4 of the AI paths): on each spline of
        /// a road type with bus lanes, or that had them as <paramref name="previous"/>, the rules no_cars and bus of all
        /// paths go and the paths of its bus lanes get them, as AI cars then keep off them and AI buses may use them. Null
        /// when nothing changes.
        /// </summary>
        private OmsiSplineChange KeepBusLanes(HashSet<int> splineIds, string previousPath, OmsiRoadType previous)
        {
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var change = KeepBusLanesCore(currentSummary, session, root, splineIds, previousPath, previous, out var error);
            if (error != null)
            {
                Debug.LogException(error);
                SetStatus((statusLabel?.text ?? string.Empty) + " " + Loc.T("roadbuilder.bus_failed", ("reason", error.Message)));
                return null;
            }
            if (change != null)
                RefreshSplineViews(change);
            return change;
        }

        private static OmsiSplineChange KeepBusLanesCore(OmsiMapSummary summary, OmsiMapSession targetSession, string root, HashSet<int> splineIds, string previousPath, OmsiRoadType previous, out Exception error)
        {
            error = null;
            var types = new Dictionary<string, OmsiRoadType>(StringComparer.OrdinalIgnoreCase);
            var edits = new List<OmsiSplinePathRules>();
            foreach (var tile in summary.Tiles)
                foreach (var spline in tile.Splines)
                {
                    if (!splineIds.Contains(spline.Id) || !OmsiRoadTypeStore.IsMade(spline.AssetPath))
                        continue;
                    var path = spline.AssetPath.Trim();
                    if (!types.TryGetValue(path, out var type))
                    {
                        try
                        {
                            var file = OmsiRelativePath.Resolve(root, path);
                            type = File.Exists(file) ? OmsiRoadTypeStore.Read(File.ReadAllBytes(file)) : null;
                        }
                        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                        {
                            type = null;
                        }
                        types[path] = type;
                    }
                    var buses = type?.BusPaths() ?? new List<int>();
                    var had = previous != null && SameAsset(path, previousPath) && previous.BusPaths().Count > 0;
                    if (buses.Count == 0 && !had)
                        continue;
                    var edit = new OmsiSplinePathRules { Tile = tile, Spline = spline, Names = new[] { "no_cars", "bus" } };
                    foreach (var bus in buses)
                    {
                        edit.Rules.Add(new OmsiPathRule(bus, "no_cars", 0));
                        edit.Rules.Add(new OmsiPathRule(bus, "bus", 0));
                    }
                    edits.Add(edit);
                }
            if (edits.Count == 0)
                return null;
            try
            {
                return targetSession.SetSplinePathRules(summary, edits);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                error = exception;
                return null;
            }
        }

        /// <summary>A stretch of one road type along a chain, which its rows are laid along.</summary>
        private sealed class RowStretch
        {
            public OmsiTileSummary Tile;
            public OmsiSplineRecord Spline;
            public OmsiRoadType Type;

            /// <summary>The rows the road type had before it was changed, taken away with its rows now.</summary>
            public readonly List<OmsiRoadRow> Old = new List<OmsiRoadRow>();

            public readonly List<OmsiChainSegment> Segments = new List<OmsiChainSegment>();
            public double From;
            public double To;
        }

        /// <summary>The splines a step built or changed, by their IDs; deleted ones no longer exist and are passed over.</summary>
        private static void CollectChangedSplines(ObjectEditStep step, HashSet<int> ids)
        {
            if (step.Group != null)
                foreach (var part in step.Group)
                    CollectChangedSplines(part, ids);
            if (step.SplineChange != null)
                foreach (var id in step.SplineChange.SplineIds)
                    ids.Add(id);
        }

        private bool RoadBuilderShown => roadBuilder != null && roadBuilder.style.display == DisplayStyle.Flex;

        /// <summary>Shows the road builder in place of the road picker, starting a new road type, or the picker again.</summary>
        private void ShowRoadBuilder(bool show)
        {
            if (roadBuilder == null || roadPanel == null)
                return;
            if (show && activeTool != EditorTool.Road)
                SetTool(EditorTool.Road);
            // A read-only map keeps the road tool off, and the builder with it.
            if (show && activeTool != EditorTool.Road)
                return;
            if (show && currentSummary != null)
            {
                var installation = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
                roadBuilder.SetInstallation(installation);
                roadBuilder.SetExcludedFolders(ExcludedContentFolders(installation));
                roadBuilder.SetProject(currentProjectName, () => CanEdit);
                // The draft stays while the window is hidden and shown again; only another map starts a new one.
                if (!string.Equals(roadBuilderMap, currentSummary.RootPath, StringComparison.OrdinalIgnoreCase))
                {
                    roadBuilderMap = currentSummary.RootPath;
                    roadBuilder.Reset();
                }
            }
            if (show)
                roadBuilder.SetChosenProfile(roadPanel.Profile);
            roadBuilder.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            UpdateRoadDock();
            // The road picker stays open beside the window (docked at the left edge, M6 step 4), so the road to take apart can still be chosen there.
            if (!show)
            {
                roadGuard.Clear();
                roadBuilder.ShowPrompt(null, false);
                roadBuilder.ClearNotice();
                roadPanel.style.display = activeTool == EditorTool.Road ? DisplayStyle.Flex : DisplayStyle.None;
            }
            mapCanvas?.ClearRoadPreview();
            if (show)
                SetStatusT("roadbuilder.status.start");
        }

        /// <summary>
        /// Closes the road type window, as its close button and Esc do. With changes not saved the question is asked inside the window
        /// (keep working, discard and close) and the window stays open until it is answered.
        /// </summary>
        private void RequestCloseRoadBuilder()
        {
            if (replacingRoadType || !RoadBuilderShown)
                return;
            if (!RoadBuilderMayYield(new SignalExit { Kind = SignalExitKind.Action, Payload = (Action)CloseRoadBuilder }))
                return;
            CloseRoadBuilder();
        }

        private void CloseRoadBuilder()
        {
            ShowRoadBuilder(false);
            SetStatusT("roadbuilder.status.closed");
        }

        /// <summary>
        /// True when the road type window may go away or be replaced now. With changes not saved the question is asked inside the window and
        /// the way out waits for the answer, so nothing is dropped unnoticed.
        /// </summary>
        private bool RoadBuilderMayYield(SignalExit exit)
        {
            if (replacingRoadType)
                return false;
            if (roadBuilder == null)
                return true;
            if (roadGuard.Request(RoadBuilderShown && roadBuilder.HasUnsavedChanges, exit))
            {
                roadBuilder.ShowPrompt(null, false);
                return true;
            }
            roadBuilder.Collapsed = false;
            roadBuilder.ShowPrompt("roadbuilder.window.prompt", true);
            SetStatusT("roadbuilder.window.prompt.status");
            return false;
        }

        private void AnswerRoadPrompt(SignalPromptChoice choice)
        {
            // Discard cleans the draft, which would make the question look stale before its answer is read.
            roadGuard.BeginAnswer();
            try
            {
                if (choice == SignalPromptChoice.Discard)
                    roadBuilder.DiscardChanges();
            }
            finally
            {
                roadGuard.EndAnswer();
            }
            var waiting = roadGuard.Pending;
            var exit = roadGuard.Answer(choice, roadBuilder.HasUnsavedChanges);
            roadBuilder.ShowPrompt(null, roadGuard.Asking);
            if (exit == null)
            {
                if (choice == SignalPromptChoice.KeepEditing)
                    waiting?.Cancelled?.Invoke();
                return;
            }
            ((Action)exit.Payload)();
        }

        /// <summary>The draft became clean by another way than the question (undo, discard, saved): the question is stale and goes away with the way out that waited.</summary>
        private void OnRoadDraftChanged()
        {
            if (roadGuard.DropIfStale(roadBuilder.HasUnsavedChanges) != null)
                roadBuilder.ShowPrompt(null, false);
        }

        /// <summary>The spline profiles to offer: the installation's and the road types made since it was listed, without those deleted since.</summary>
        private IEnumerable<string> RoadProfilePaths()
        {
            var paths = new List<string>();
            var root = currentSummary != null ? OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath) : null;
            bool Exists(string path) => root == null || !OmsiRoadTypeStore.IsMade(path) || File.Exists(OmsiRelativePath.Resolve(root, path));
            if (installationCatalog?.SplineProfiles != null)
                paths.AddRange(installationCatalog.SplineProfiles.FindAll(path => Exists(path)));
            foreach (var made in madeRoadTypes)
                if (Exists(made) && !paths.Exists(path => string.Equals(path, made, StringComparison.OrdinalIgnoreCase)))
                    paths.Add(made);
            return paths;
        }

        /// <summary>
        /// Makes a new road type (also a copy of a saved one, Save as new type): writes it under the project's folder, adds it to My roads and
        /// chooses it. The window takes the path as the saved state; a failure leaves the draft as it is and returns the text of why.
        /// </summary>
        private RoadSaveResult SaveRoadType(string name, OmsiRoadType type)
        {
            if (replacingRoadType)
                return RoadSaveResult.Failed(Loc.T("roadbuilder.window.error.invalid", ("reason", string.Empty)));
            if (currentSummary == null)
                return RoadSaveResult.Failed(Loc.T("roadbuilder.window.error.invalid", ("reason", string.Empty)));
            if (!CanEdit)
            {
                var message = ReadOnlyMessage("readonly.action.make_road_types");
                SetStatus(message);
                return RoadSaveResult.Failed(message);
            }
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            string path;
            try
            {
                path = OmsiRoadTypeStore.Write(root, currentProjectName, name, type);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                SetStatusT("roadbuilder.status.make_failed", ("reason", exception.Message));
                return RoadSaveResult.Failed(RoadSaveFailure(exception));
            }
            madeRoadTypes.Add(path);
            UpdateRoadProfiles();
            roadPanel.ChooseProfile(path);
            roadPanel.ShowTab("My roads");
            roadBuilder.SetChosenProfile(roadPanel.Profile);
            SetStatusT("roadbuilder.status.made", ("name", Path.GetFileNameWithoutExtension(path)), ("width", type.Width), ("path", path));
            return RoadSaveResult.Saved(path);
        }

        /// <summary>The text of a failed save: what failed in the language of the window, with the reason of the system and the file that is missing.</summary>
        private static string RoadSaveFailure(Exception exception)
        {
            var file = (exception as FileNotFoundException)?.FileName;
            return Loc.T(RoadTypeWindowRules.SaveFailureKey(exception), ("reason", TrimReason(exception.Message)), ("file", string.IsNullOrEmpty(file) ? "?" : Path.GetFileName(file))); // i18n:keys
        }

        /// <summary>A message of the system without its closing full stop, which the texts of the window add after it themselves.</summary>
        private static string TrimReason(string message)
        {
            return (message ?? string.Empty).Trim().TrimEnd('.');
        }

        /// <summary>What of the open map uses the road type the window edits: its splines and the junctions made with it.</summary>
        private OmsiRoadTypeUsage RoadTypeUsage()
        {
            var path = roadBuilder?.EditingPath;
            if (currentSummary == null || path == null)
                return new OmsiRoadTypeUsage(0, null);
            return OmsiRoadTypeUsage.Of(currentSummary, OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), path);
        }

        /// <summary>Opens a road type the builder made, as the pencil on its tile in My roads does.</summary>
        private void EditRoadType(string path)
        {
            if (replacingRoadType || currentSummary == null || string.IsNullOrWhiteSpace(path))
                return;
            // Opening another road type replaces the draft: with changes not saved the window asks first and opens it after the answer.
            if (RoadBuilderShown && !RoadBuilderMayYield(new SignalExit { Kind = SignalExitKind.Action, Payload = (Action)(() => EditRoadType(path)) }))
                return;
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var name = Path.GetFileNameWithoutExtension(path);
            OmsiRoadType type;
            try
            {
                type = OmsiRoadTypeStore.Read(File.ReadAllBytes(OmsiRelativePath.Resolve(root, path)));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                SetStatusT("roadbuilder.status.unreadable", ("name", name), ("reason", exception.Message));
                return;
            }
            if (type == null)
            {
                SetStatusT("roadbuilder.status.no_lanes", ("name", name));
                return;
            }
            ShowRoadBuilder(true);
            var uses = SplinesUsing(path);
            roadBuilder.Edit(path, type, uses);
            if (roadBuilder.OwnedByProject)
                SetStatusT("roadbuilder.status.edit", ("name", name), ("uses", uses));
            else
                SetStatusT("roadbuilder.status.edit_foreign", ("name", name));
        }

        /// <summary>How many splines of the map use a profile.</summary>
        private int SplinesUsing(string path)
        {
            var count = 0;
            if (currentSummary != null)
                foreach (var tile in currentSummary.Tiles)
                    foreach (var spline in tile.Splines)
                        if (SameAsset(spline.AssetPath, path))
                            count++;
            return count;
        }

        private static bool SameAsset(string a, string b)
        {
            return OmsiWholeRoad.SameAsset(a, b);
        }

        private sealed class RoadTypeReplaceInput
        {
            public OmsiMapSummary Summary;
            public OmsiMapSession Session;
            public string Root;
            public string ProjectName;
            public string Path;
            public string Name;
            public OmsiRoadType Type;
            public Func<OmsiRoadTypeChange> Write;
        }

        private sealed class RoadTypeReplaceResult
        {
            public OmsiRoadTypeChange Change;
            public Exception ReplaceException;
            public readonly List<ObjectEditStep> Parts = new List<ObjectEditStep>();
            public readonly List<OmsiSplineChange> SplineChangesToRefresh = new List<OmsiSplineChange>();
            public readonly List<string> Stayed = new List<string>();
            public readonly List<string> RowsFailed = new List<string>();
            public readonly List<Exception> LoggedExceptions = new List<Exception>();
            public readonly List<IReadOnlyList<string>> LostSignalWays = new List<IReadOnlyList<string>>();
            public Exception BusRulesException;
            public int JunctionCount;
            public int RowObjectCount;
            public bool KeepConnections;
        }

        /// <summary>
        /// Captures the immutable inputs for a road type replacement on the main thread, or returns a failure result
        /// when the map is closed, read-only, or no road type is being edited.
        /// </summary>
        private bool TryPrepareReplaceRoadType(OmsiRoadType type, out RoadTypeReplaceInput input, out RoadSaveResult failure)
        {
            input = null;
            failure = null;
            var path = roadBuilder.EditingPath;
            if (currentSummary == null || path == null)
            {
                failure = RoadSaveResult.Failed(Loc.T("roadbuilder.window.error.invalid", ("reason", string.Empty)));
                return false;
            }
            if (!CanEdit)
            {
                var message = ReadOnlyMessage("readonly.action.change_road_types");
                SetStatus(message);
                failure = RoadSaveResult.Failed(message);
                return false;
            }
            input = new RoadTypeReplaceInput
            {
                Summary = currentSummary,
                Session = session,
                Root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath),
                ProjectName = currentProjectName,
                Path = path,
                Name = Path.GetFileNameWithoutExtension(path),
                Type = type
            };
            return true;
        }

        /// <summary>
        /// Writes the road type being edited anew (ADR 049, stage 3) off the main thread: every spline of it changes, and the junctions of the
        /// map made with it are made again for its new cross-section, keeping their markings; their lane connections stay
        /// while the road type keeps its traffic lanes each way. All of it is one undo step.
        /// </summary>
        private RoadSaveResult ReplaceRoadType(OmsiRoadType type)
        {
            if (replacingRoadType)
                return RoadSaveResult.Saved(null);
            if (!TryPrepareReplaceRoadType(type, out var input, out var failure))
                return failure;

            replacingRoadType = true;
            var generation = ++roadTypeReplaceGeneration;
            var summary = input.Summary;
            roadBuilder.BeginAsyncSave();
            SetStatus("Updating road type " + input.Name + "...");
            var task = Task.Run(() => ExecuteReplaceRoadTypeBatch(input));
            roadTypeReplaceTask = task;

            var host = rootElement ?? (VisualElement)roadBuilder;
            IVisualElementScheduledItem poll = null;
            poll = host.schedule.Execute(() =>
            {
                if (!task.IsCompleted)
                    return;
                poll.Pause();
                if (generation != roadTypeReplaceGeneration || !ReferenceEquals(task, roadTypeReplaceTask))
                    return;
                roadTypeReplaceTask = null;
                replacingRoadType = false;

                if (!ReferenceEquals(summary, currentSummary))
                {
                    roadBuilder?.CancelAsyncSave();
                    return;
                }

                if (task.IsFaulted)
                {
                    var error = task.Exception?.GetBaseException() ?? new InvalidOperationException("Road type replacement failed.");
                    Debug.LogException(error);
                    SetStatusT("roadbuilder.status.change_failed", ("name", input.Name), ("reason", error.Message));
                    roadBuilder?.FinishAsyncSave(null, RoadSaveFailure(error));
                    return;
                }

                var saveResult = ApplyReplaceRoadTypeResult(input, task.Result);
                if (saveResult.Error != null)
                    roadBuilder?.FinishAsyncSave(null, saveResult.Error);
                else
                    roadBuilder?.FinishAsyncSave(saveResult.Path, null);
            }).Every(50);

            return RoadSaveResult.Saved(null);
        }

        /// <summary>Synchronous road type replacement for command-line checks that expect immediate completion before subsequent arguments run.</summary>
        private RoadSaveResult ReplaceRoadTypeSync(OmsiRoadType type)
        {
            if (!TryPrepareReplaceRoadType(type, out var input, out var failure))
                return failure;
            var batch = ExecuteReplaceRoadTypeBatch(input);
            return ApplyReplaceRoadTypeResult(input, batch);
        }

        /// <summary>What writing a road type anew changed in the map, as the steps of one undo step and what the status line tells.</summary>
        private sealed class RoadTypeReplacement
        {
            public readonly List<ObjectEditStep> Parts = new List<ObjectEditStep>();
            public int Junctions;
            public readonly List<string> Stayed = new List<string>();
            public bool KeepConnections;
            public int RowObjects;
            public readonly List<string> RowsFailed = new List<string>();
        }

        /// <summary>
        /// The work of <see cref="ReplaceRoadType"/> for one road type, without the history and the status: <paramref name="write"/> writes
        /// the file (after the rows and junctions that depend on its old state are found) and gives its change; the junctions are made
        /// again, the rows and the bus lanes laid anew. The caller pushes the <see cref="RoadTypeReplacement.Parts"/> as one step. Null
        /// when <paramref name="write"/> failed (<paramref name="failure"/> says why; nothing changed) or gave no change (failure null).
        /// </summary>
        private RoadTypeReplacement ReplaceRoadTypeParts(string path, OmsiRoadType type, Func<OmsiRoadTypeChange> write, out Exception failure)
        {
            failure = null;
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var input = new RoadTypeReplaceInput
            {
                Summary = currentSummary,
                Session = session,
                Root = root,
                ProjectName = currentProjectName,
                Path = path,
                Name = Path.GetFileNameWithoutExtension(path),
                Type = type,
                Write = write
            };
            var batch = ExecuteReplaceRoadTypeBatch(input);
            foreach (var exception in batch.LoggedExceptions)
                Debug.LogException(exception);
            foreach (var lost in batch.LostSignalWays)
                Debug.LogWarning("Signals: ways no longer in the junction lost their group: " + string.Join(" ", lost));
            if (batch.ReplaceException != null)
            {
                failure = batch.ReplaceException;
                return null;
            }
            if (batch.Change == null)
                return null;
            AfterRoadTypeChange(batch.Change.AssetPath);
            foreach (var spline in batch.SplineChangesToRefresh)
                RefreshSplineViews(spline);
            if (batch.BusRulesException != null)
                Debug.LogException(batch.BusRulesException);
            roadPorts = null;
            rowLayout = null;
            rowObjects = null;
            var replacement = new RoadTypeReplacement
            {
                Junctions = batch.JunctionCount,
                KeepConnections = batch.KeepConnections,
                RowObjects = batch.RowObjectCount
            };
            replacement.Parts.AddRange(batch.Parts);
            replacement.Stayed.AddRange(batch.Stayed);
            replacement.RowsFailed.AddRange(batch.RowsFailed);
            return replacement;
        }

        /// <summary>Pure Editor.OMSI batch work for replacing a road type, rebuilding affected junctions, relaying attachment rows, and updating bus lanes.</summary>
        private static RoadTypeReplaceResult ExecuteReplaceRoadTypeBatch(RoadTypeReplaceInput input)
        {
            var result = new RoadTypeReplaceResult();
            var junctions = OmsiRoadTypeUsage.Of(input.Summary, input.Root, input.Path).Junctions;
            result.JunctionCount = junctions.Count;
            var profiles = new OmsiSplineProfileCatalog(input.Root);
            var junctionCatalog = new OmsiJunctionCatalog(input.Root);
            // The roads whose rows go before the junctions are made again: those of the road type and those joined to the
            // junctions, as rows on a road that is cut back to a moved connection point would keep it from moving.
            var rowRoads = new HashSet<int>();
            foreach (var tile in input.Summary.Tiles)
                foreach (var spline in tile.Splines)
                    if (SameAsset(spline.AssetPath, input.Path))
                        rowRoads.Add(spline.Id);
            foreach (var junction in junctions)
            {
                var made = OmsiGeneratedJunction.Read(input.Root, junction.Value.AssetPath, profiles.Get);
                var rebuild = made != null ? OmsiJunctionRebuild.Prepare(input.Summary, junctionCatalog, made, junction.Key, junction.Value) : null;
                if (rebuild != null)
                    for (var arm = 0; arm < made.Arms.Count; arm++)
                        if (rebuild.JoinedAt(arm) != null)
                            rowRoads.Add(rebuild.JoinedAt(arm).Spline.Id);
            }

            OmsiRoadTypeChange change;
            try
            {
                change = input.Write != null ? input.Write() : OmsiRoadTypeStore.Replace(input.Root, input.Path, input.Type);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                result.ReplaceException = exception;
                return result;
            }
            if (change == null)
                return result;
            result.Change = change;
            result.Parts.Add(new ObjectEditStep { RoadTypeChange = change });
            input.Session?.ForgetProfiles();
            profiles.Clear();
            var previous = OmsiRoadTypeStore.Read(change.Before);
            var keptRows = new HashSet<string>();
            foreach (var rowChange in TakeRows(input.Summary, input.Session, input.Root, rowRoads, input.Path, previous, keptRows, result.LoggedExceptions))
                result.Parts.Add(new ObjectEditStep { AttachmentChange = rowChange });

            result.KeepConnections = SameTrafficLanes(previous, input.Type);
            var plain = OmsiRelativePath.ResolveExistingAssetPath(input.Root, PlainAsphalt);
            foreach (var junction in junctions)
            {
                var steps = RemakeJunction(input.Summary, input.Session, input.Root, input.ProjectName, profiles, junctionCatalog, plain,
                    junction.Key, junction.Value, result.KeepConnections, result.LoggedExceptions, result.LostSignalWays, out var problem);
                if (steps == null)
                {
                    result.Stayed.Add("#" + junction.Value.Id + " (" + problem + ")");
                    continue;
                }
                foreach (var step in steps)
                {
                    if (step is OmsiSplineChange spline)
                    {
                        result.SplineChangesToRefresh.Add(spline);
                        result.Parts.Add(new ObjectEditStep { SplineChange = spline });
                        rowRoads.UnionWith(spline.SplineIds);
                    }
                    else if (step is OmsiObjectChange item)
                        result.Parts.Add(new ObjectEditStep { TileX = item.Tile.X, TileY = item.Tile.Y, ObjectId = item.Record.Id, Change = item });
                }
            }

            // The rows stand anew along every road of the type, at the new cross-section, and along the roads led to the junctions.
            foreach (var tile in input.Summary.Tiles)
                foreach (var spline in tile.Splines)
                    if (SameAsset(spline.AssetPath, input.Path))
                        rowRoads.Add(spline.Id);
            var rowChanges = LayRows(input.Summary, input.Session, input.Root, rowRoads, keptRows, result.RowsFailed, result.LoggedExceptions, out result.RowObjectCount);
            foreach (var rowChange in rowChanges)
                result.Parts.Add(new ObjectEditStep { AttachmentChange = rowChange });

            // Its bus lanes stay kept for buses where their paths are now.
            var ofType = new HashSet<int>();
            foreach (var tile in input.Summary.Tiles)
                foreach (var spline in tile.Splines)
                    if (SameAsset(spline.AssetPath, input.Path))
                        ofType.Add(spline.Id);
            var busRules = KeepBusLanesCore(input.Summary, input.Session, input.Root, ofType, input.Path, previous, out result.BusRulesException);
            if (busRules != null)
            {
                result.SplineChangesToRefresh.Add(busRules);
                result.Parts.Add(new ObjectEditStep { SplineChange = busRules });
            }
            return result;
        }

        /// <summary>Applies the completed road type replacement batch to Unity renderers, undo history, and UI state on the main thread.</summary>
        private RoadSaveResult ApplyReplaceRoadTypeResult(RoadTypeReplaceInput input, RoadTypeReplaceResult result)
        {
            foreach (var exception in result.LoggedExceptions)
                Debug.LogException(exception);
            foreach (var lost in result.LostSignalWays)
                Debug.LogWarning("Signals: ways no longer in the junction lost their group: " + string.Join(" ", lost));
            if (result.ReplaceException != null)
            {
                Debug.LogException(result.ReplaceException);
                SetStatusT("roadbuilder.status.change_failed", ("name", input.Name), ("reason", result.ReplaceException.Message));
                return RoadSaveResult.Failed(RoadSaveFailure(result.ReplaceException));
            }

            AfterRoadTypeChange(result.Change.AssetPath);
            foreach (var spline in result.SplineChangesToRefresh)
                RefreshSplineViews(spline);
            if (result.BusRulesException != null)
                Debug.LogException(result.BusRulesException);
            roadPorts = null;
            rowLayout = null;
            rowObjects = null;
            PushHistory(new ObjectEditStep { Group = result.Parts, Description = Loc.T("roadbuilder.step.change", ("name", input.Name)) });
            StartInstallationScan(true);
            RefreshAfterChange(null);
            roadPanel.ChooseProfile(input.Path);
            // The window stays open and takes its draft as the saved state now.
            roadBuilder.SetChosenProfile(roadPanel.Profile);
            var uses = SplinesUsing(input.Path);
            var remade = result.JunctionCount - result.Stayed.Count;
            var status = Loc.T("roadbuilder.status.changed", ("name", input.Name), ("width", input.Type.Width), ("uses", uses), ("remade", remade),
                ("every", result.KeepConnections ? "no" : "yes"),
                ("hasStayed", result.Stayed.Count > 0 ? "yes" : "no"), ("stayed", string.Join(", ", result.Stayed)), ("rows", result.RowObjectCount),
                ("hasFailed", result.RowsFailed.Count > 0 ? "yes" : "no"), ("failed", string.Join(", ", result.RowsFailed)));
            if (result.BusRulesException != null)
                status += " " + Loc.T("roadbuilder.bus_failed", ("reason", result.BusRulesException.Message));
            SetStatus(status);
            return RoadSaveResult.Saved(input.Path);
        }

        /// <summary>Whether two road types have as many lanes for traffic each way, so lane connections through junctions still fit.</summary>
        private static bool SameTrafficLanes(OmsiRoadType before, OmsiRoadType after)
        {
            if (before == null || after == null)
                return false;
            int Count(OmsiRoadType type, OmsiRoadLaneDirection direction) =>
                type.Lanes.FindAll(lane => (lane.Kind == OmsiRoadLaneKind.Driving || lane.Kind == OmsiRoadLaneKind.Bus) && lane.Direction == direction).Count;
            return Count(before, OmsiRoadLaneDirection.Forward) == Count(after, OmsiRoadLaneDirection.Forward) &&
                   Count(before, OmsiRoadLaneDirection.Backward) == Count(after, OmsiRoadLaneDirection.Backward);
        }

        /// <summary>
        /// Makes a junction the editor made again with the profiles of its arms as they are now, as changing its markings does,
        /// and leads the roads joined to its moved connection points. Null with the reason when it stays as it was.
        /// </summary>
        private static List<object> RemakeJunction(OmsiMapSummary summary, OmsiMapSession targetSession, string root, string projectName,
            OmsiSplineProfileCatalog profiles, OmsiJunctionCatalog junctionCatalog, string plain,
            OmsiTileSummary tile, OmsiObjectRecord record, bool keepConnections,
            List<Exception> loggedExceptions, List<IReadOnlyList<string>> lostSignalWays, out string problem)
        {
            problem = null;
            var made = OmsiGeneratedJunction.Read(root, record.AssetPath, profiles.Get);
            if (made == null)
            {
                problem = Loc.T("roadbuilder.problem.unreadable");
                return null;
            }
            var rebuild = OmsiJunctionRebuild.Prepare(summary, junctionCatalog, made, tile, record);
            if (rebuild == null)
            {
                problem = Loc.T("roadbuilder.problem.mismatch");
                return null;
            }
            var turn = rebuild.PlanTurn(0, made.Arms[0].HeadingDegrees, plain);
            if (turn.HasErrors)
            {
                problem = turn.Problem ?? Loc.T("roadbuilder.problem.keep");
                return null;
            }
            string assetPath;
            try
            {
                var generated = OmsiJunctionGenerator.Junction(turn.Arms, plain, "Mapforge " + made.Name, made.Markings, made.Areas, made.Arrows,
                    keepConnections ? made.Connections : null, made.Signals, made.Points, made.UnreadPointEntries, made.Wear);
                if (generated != null && generated.LostSignalWays.Count > 0)
                    lostSignalWays.Add(new List<string>(generated.LostSignalWays));
                assetPath = OmsiGeneratedObjectStore.WriteObject(root, projectName, made.Name, generated, record.AssetPath).AssetPath;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                loggedExceptions.Add(exception);
                problem = exception.Message;
                return null;
            }
            OmsiJunctionInsertionResult result;
            try
            {
                result = targetSession.RebuildJunction(summary, rebuild, turn, assetPath);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                loggedExceptions.Add(exception);
                RemoveUnplacedObjectStatic(root, assetPath, exception);
                problem = exception.Message;
                return null;
            }
            if (!result.Succeeded)
            {
                RemoveUnplacedObjectStatic(root, assetPath);
                problem = Loc.T("roadbuilder.problem.references", ("references", DescribeReferences(result.Blockers)));
                return null;
            }
            return new List<object>(result.Steps);
        }

        private static void RemoveUnplacedObjectStatic(string root, string assetPath, Exception failure = null)
        {
            if (string.IsNullOrEmpty(assetPath) || OmsiMapSession.HoldsRollBackFailure(failure))
                return;
            try
            {
                OmsiGeneratedObjectStore.Remove(root, assetPath);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                Debug.LogWarning("The folder made for " + assetPath + " stays, as it could not be removed: " + exception.Message);
            }
        }

        /// <summary>
        /// After a road type's file changed, by saving, deleting, undo or redo: the profiles are read again and the splines
        /// of it drawn anew; the road picker draws its preview again and lists it while it exists.
        /// </summary>
        private void AfterRoadTypeChange(string path)
        {
            roadProfiles = null;
            session?.ForgetProfiles();
            roadGuideLines = null;
            if (currentSummary == null)
                return;
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            if (File.Exists(OmsiRelativePath.Resolve(root, path)))
                madeRoadTypes.Add(path);
            else
                madeRoadTypes.Remove(path);
            var tiles = currentSummary.Tiles.FindAll(tile => tile.Splines.Exists(spline => SameAsset(spline.AssetPath, path)));
            if (groundRenderer != null && !groundRenderer.RefreshProfiles(tiles))
                Debug.Log("Spline surfaces of the changed road type are built once the ground has finished loading.");
            mapCanvas?.RefreshSplines();
            roadPanel?.ForgetProfile(path);
            UpdateRoadProfiles();
        }

        /// <summary>
        /// Deletes the road type being edited, once the person confirmed in the window, no spline of the map uses it and the search finds no
        /// map of the installation, no workspace tile and no made junction naming it. The window shows what stops it. Undo writes it back.
        /// </summary>
        private void DeleteRoadType()
        {
            if (replacingRoadType)
                return;
            var path = roadBuilder.EditingPath;
            if (currentSummary == null || path == null)
                return;
            var name = Path.GetFileNameWithoutExtension(path);
            if (!CanEdit)
            {
                var message = ReadOnlyMessage("readonly.action.delete_road_types");
                SetStatus(message);
                roadBuilder.DeleteFailed(message, false);
                return;
            }
            var uses = SplinesUsing(path);
            if (uses > 0)
            {
                SetStatusT("roadbuilder.status.stays_splines", ("name", name), ("uses", uses));
                roadBuilder.DeleteFailed(Loc.T("roadbuilder.window.delete.blocked", ("name", name), ("pieces", uses), ("junctions", 0)), false);
                return;
            }
            // A search of an earlier request may still run (the window was closed and shows another road type): this request replaces it,
            // and the poll of the old one sees that its task is no longer the current one and drops the result.
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath);
            var workspace = session?.Workspace?.WorkspacePath;
            var task = Task.Run(() => OmsiRoadTypeStore.UsedBy(root, workspace, path));
            roadTypeUsers = task;
            SetStatusT("roadbuilder.status.looking", ("name", name));
            IVisualElementScheduledItem poll = null;
            poll = roadBuilder.schedule.Execute(() =>
            {
                if (!task.IsCompleted)
                    return;
                poll.Pause();
                if (!ReferenceEquals(task, roadTypeUsers))
                    return;
                roadTypeUsers = null;
                // The window was closed or shows another road type by now: the answer is about something that is not asked any more.
                if (!RoadBuilderShown || !string.Equals(roadBuilder.EditingPath, path, StringComparison.OrdinalIgnoreCase))
                    return;
                if (task.IsFaulted)
                {
                    Debug.LogException(task.Exception);
                    var reason = task.Exception?.GetBaseException().Message ?? string.Empty;
                    SetStatusT("roadbuilder.status.look_failed", ("name", name), ("reason", reason));
                    roadBuilder.DeleteFailed(Loc.T("roadbuilder.window.delete.look_failed", ("name", name), ("reason", TrimReason(reason))), true);
                    return;
                }
                if (task.Result != null)
                {
                    var made = task.Result.EndsWith(".sco", StringComparison.OrdinalIgnoreCase) ? "yes" : "no";
                    SetStatusT("roadbuilder.status.stays_named", ("name", name), ("users", task.Result), ("made", made));
                    roadBuilder.DeleteFailed(Loc.T("roadbuilder.window.delete.named", ("name", name), ("users", task.Result), ("made", made)), false);
                    return;
                }
                // The map may have changed while the search ran (an edit or an undo): check what uses the road type once more, right before deleting.
                var now = OmsiRoadTypeUsage.Of(currentSummary, root, path);
                if (!RoadTypeWindowRules.MayDelete(now.Pieces, now.JunctionCount))
                {
                    SetStatusT("roadbuilder.status.stays_splines", ("name", name), ("uses", now.Pieces + now.JunctionCount));
                    roadBuilder.DeleteFailed(Loc.T("roadbuilder.window.delete.blocked", ("name", name), ("pieces", now.Pieces), ("junctions", now.JunctionCount)), false);
                    return;
                }
                OmsiRoadTypeChange change;
                try
                {
                    change = OmsiRoadTypeStore.Delete(root, path);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
                {
                    Debug.LogException(exception);
                    SetStatusT("roadbuilder.status.delete_failed", ("name", name), ("reason", exception.Message));
                    roadBuilder.DeleteFailed(Loc.T("roadbuilder.window.delete.failed", ("name", name), ("reason", TrimReason(exception.Message))), true);
                    return;
                }
                PushHistory(new ObjectEditStep { RoadTypeChange = change, Description = Loc.T("roadbuilder.step.delete", ("name", name)) });
                AfterRoadTypeChange(path);
                // The draft is of a road type that is gone: the window starts over with a new one and closes.
                roadBuilder.Reset();
                ShowRoadBuilder(false);
                SetStatusT("roadbuilder.status.deleted", ("name", name));
            }).Every(100);
        }

        /// <summary>
        /// Reload for a stale draft: reads the road type as the file holds it now and opens it clean, which drops the draft and its history.
        /// A file that is gone or holds no road type leaves the draft as it is.
        /// </summary>
        private void ReloadRoadType()
        {
            if (replacingRoadType)
                return;
            var path = roadBuilder.EditingPath;
            if (currentSummary == null || path == null)
                return;
            var name = Path.GetFileNameWithoutExtension(path);
            OmsiRoadType type;
            try
            {
                type = OmsiRoadTypeStore.Read(File.ReadAllBytes(OmsiRelativePath.Resolve(OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), path)));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                SetStatusT("roadbuilder.status.unreadable", ("name", name), ("reason", exception.Message));
                return;
            }
            if (type == null)
            {
                SetStatusT("roadbuilder.status.no_lanes", ("name", name));
                return;
            }
            var uses = SplinesUsing(path);
            roadBuilder.Edit(path, type, uses);
            SetStatusT("roadbuilder.status.edit", ("name", name), ("uses", uses));
        }

        /// <summary>
        /// After a map undo or redo changed the file of a road type: the window tells its draft the file reads otherwise now, or as before
        /// again. Only the road type the window edits matters.
        /// </summary>
        private void CheckRoadDraftStale(string path)
        {
            if (roadBuilder == null || currentSummary == null || roadBuilder.EditingPath == null || !SameAsset(roadBuilder.EditingPath, path))
                return;
            OmsiRoadType onDisk = null;
            try
            {
                var file = OmsiRelativePath.Resolve(OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), path);
                if (File.Exists(file))
                    onDisk = OmsiRoadTypeStore.Read(File.ReadAllBytes(file));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogException(exception);
            }
            roadBuilder.CheckSaved(onDisk);
        }

        /// <summary>
        /// Takes the road chosen in the road tool apart into lanes for From the chosen road: a road type made with the builder is read as it is,
        /// any other profile is taken apart (ADR 049). Changes neither the road nor the window; the window decides what to do with the result.
        /// </summary>
        private RoadChosenSource ResolveChosenRoad(string path)
        {
            if (currentSummary == null || path == null)
                return null;
            var source = new RoadChosenSource { Path = path, Name = Path.GetFileNameWithoutExtension(path) };
            if (OmsiRoadTypeStore.IsMade(path))
            {
                try
                {
                    source.Type = OmsiRoadTypeStore.Read(File.ReadAllBytes(OmsiRelativePath.Resolve(OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), path)));
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    source.Type = null;
                }
            }
            if (source.Type == null)
            {
                var profile = RoadProfiles().Get(path);
                source.Type = profile != null ? OmsiRoadType.TakeApart(profile, source.Notes) : null;
            }
            return source;
        }

        /// <summary>The window took the chosen road's lanes as its draft: the status line tells so, with the remarks of the taking apart.</summary>
        private void OnChosenRoadTaken(RoadChosenSource source)
        {
            SetStatusT("roadbuilder.status.split", ("name", source.Name), ("count", source.Type.Lanes.Count), ("width", source.Type.Width),
                ("hasNotes", source.Notes.Count > 0 ? "yes" : "no"), ("notes", source.NotesText()));
        }

        /// <summary>
        /// Command line, with <c>-roadBuilder</c>, for the window: <c>-roadBuilderWindowAt x y [width height]</c> puts it there (pixels of the
        /// area around it), <c>-roadBuilderCollapse</c> collapses it, <c>-roadBuilderTemplates</c> shows the templates, <c>-roadBuilderChoose x.sli</c> chooses a road in the road list (for From the chosen road), <c>-roadBuilderPalette</c> opens Add element, <c>-roadBuilderEquipment</c> opens the properties' Equipment, <c>-roadBuilderDo cmd,cmd</c> does what a person would do (see <see cref="RoadTypeWindow.RunCommands"/>), <c>-roadBuilderUndo [n]</c>
        /// and <c>-roadBuilderRedo [n]</c> act on its draft, <c>-roadBuilderDiscard</c> clicks Discard and <c>-roadBuilderClose</c> clicks its
        /// close button (which asks when the draft has changes); <c>-roadBuilderPromptAnswer discard|keep</c> answers that question.
        /// </summary>
        private void RunRoadWindowArguments(string[] args)
        {
            if (roadBuilder == null)
                return;
            int Number(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : -1;
            int Count(string name)
            {
                var at = Array.IndexOf(args, name);
                return at >= 0 && at + 1 < args.Length && Number(args[at + 1]) > 0 ? Number(args[at + 1]) : 1;
            }
            var place = Array.IndexOf(args, "-roadBuilderWindowAt");
            if (place >= 0 && place + 2 < args.Length)
            {
                var hasSize = place + 4 < args.Length && Number(args[place + 3]) > 0 && Number(args[place + 4]) > 0;
                roadBuilder.PlaceAt(Number(args[place + 1]), Number(args[place + 2]), hasSize ? Number(args[place + 3]) : 0f, hasSize ? Number(args[place + 4]) : 0f);
            }
            var chooseAt = Array.IndexOf(args, "-roadBuilderChoose");
            if (chooseAt >= 0 && chooseAt + 1 < args.Length && roadPanel != null)
            {
                roadPanel.ChooseProfile(args[chooseAt + 1]);
                roadBuilder.SetChosenProfile(roadPanel.Profile);
            }
            if (Array.IndexOf(args, "-roadBuilderTemplates") >= 0)
                roadBuilder.ShowTemplates(true);
            if (Array.IndexOf(args, "-roadBuilderPalette") >= 0)
                roadBuilder.ShowPalette();
            if (Array.IndexOf(args, "-roadBuilderEquipment") >= 0)
                roadBuilder.ShowEquipment();
            var doAt = Array.IndexOf(args, "-roadBuilderDo");
            if (doAt >= 0 && doAt + 1 < args.Length)
                roadBuilder.RunCommands(args[doAt + 1]);
            if (Array.IndexOf(args, "-roadBuilderUndo") >= 0)
                for (var count = Count("-roadBuilderUndo"); count > 0; count--)
                    roadBuilder.UndoDraft();
            if (Array.IndexOf(args, "-roadBuilderRedo") >= 0)
                for (var count = Count("-roadBuilderRedo"); count > 0; count--)
                    roadBuilder.RedoDraft();
            if (Array.IndexOf(args, "-roadBuilderDiscard") >= 0)
                roadBuilder.DiscardChanges();
            if (Array.IndexOf(args, "-roadBuilderCollapse") >= 0)
                roadBuilder.Collapsed = true;
            if (Array.IndexOf(args, "-roadBuilderClose") >= 0)
                RequestCloseRoadBuilder();
            var answerAt = Array.IndexOf(args, "-roadBuilderPromptAnswer");
            var answer = answerAt >= 0 && answerAt + 1 < args.Length ? args[answerAt + 1] : null;
            if (answer == "discard")
                AnswerRoadPrompt(SignalPromptChoice.Discard);
            else if (answer == "keep")
                AnswerRoadPrompt(SignalPromptChoice.KeepEditing);
            Debug.Log("Road builder window: " + roadBuilder.Type.Describe() + " | changes " + roadBuilder.HasUnsavedChanges + " | shown " + RoadBuilderShown + " | " + statusLabel?.text);
        }

        /// <summary>
        /// For command-line checks: opens the road builder, a road type made with it (<paramref name="edit"/>) or the lanes
        /// taken from a profile (<paramref name="from"/>), takes the lanes given (as in the .sli line, such as
        /// <c>"walk 3 | drive 3.25 back | drive 3.25 | walk 3"</c>), picks a lane or the line after lane n, and saves under
        /// a name, saves the road type edited over itself or deletes it when asked. The status goes to the log as "Road builder:".
        /// </summary>
        private void RunRoadBuilderArgument(string lanes, string select, string line, string saveName, string edit, string from, bool replace, bool delete)
        {
            ShowRoadBuilder(true);
            // The window keeps its draft when it is shown again; a check by command line starts from a new road type, as it always did.
            roadBuilder.Reset();
            if (edit != null)
                EditRoadType(edit.Trim());
            if (from != null)
            {
                roadPanel.ChooseProfile(from.Trim());
                roadBuilder.SetChosenProfile(roadPanel.Profile);
                var source = ResolveChosenRoad(roadPanel.Profile);
                if (source?.Type != null)
                {
                    roadBuilder.SetType(source.Type);
                    OnChosenRoadTaken(source);
                }
                else
                    SetStatusT("roadbuilder.status.nothing_to_split", ("name", source?.Name ?? string.Empty));
            }
            if (!string.IsNullOrWhiteSpace(lanes))
            {
                if (OmsiRoadType.TryParse(lanes, out var type))
                    roadBuilder.SetType(type);
                else
                    Debug.LogWarning("Road builder: the lanes \"" + lanes + "\" cannot be read.");
            }
            if (int.TryParse(select, out var lane))
                roadBuilder.SelectLane(lane - 1);
            if (int.TryParse(line, out var after))
                roadBuilder.SelectLine(after - 1);
            var shown = roadBuilder.Type.Describe();
            if (saveName != null)
            {
                roadBuilder.SetName(saveName);
                var saved = SaveRoadType(roadBuilder.RoadName, roadBuilder.Type);
                if (saved.Path != null)
                    roadBuilder.Saved(saved.Path);
            }
            else if (replace && roadBuilder.EditingPath != null)
            {
                var replaced = ReplaceRoadTypeSync(roadBuilder.Type);
                if (replaced.Path != null)
                    roadBuilder.Saved(replaced.Path);
            }
            else if (delete && roadBuilder.EditingPath != null)
                DeleteRoadType();
            Debug.Log("Road builder: " + shown + " | " + statusLabel?.text);
        }
    }
}
