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
    /// The inspector of a road piece with one mouth (ADR 106, M1 step 8): the corners (radius, flare, kind), the behaviour of each side layer at
    /// either corner, the user's layer kinds and what the piece says about itself. Every change makes the piece again from its own
    /// definition (<see cref="OmsiRoadPieceEditing"/>), as one undo step; what would move the end of its arm, or touch a timetable,
    /// stays out with the reason.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private const string PieceMirrorKey = "Mapforge.PieceMirrorCorners";

        private sealed class PieceView
        {
            public OmsiRoadPieceDefinition Definition;

            /// <summary>The layers on the mouth's side, from the carriageway outwards.</summary>
            public List<OmsiCrossSectionLayer> Layers = new List<OmsiCrossSectionLayer>();

            public List<string> Warnings = new List<string>();
            public string Problem;

            /// <summary>The piece built again from its definition, for its connection points; null when it could not be built.</summary>
            public OmsiRoadPieceModel Model;
        }

        private readonly Dictionary<string, PieceView> pieceViews = new Dictionary<string, PieceView>(StringComparer.OrdinalIgnoreCase);

        private bool PieceMirror
        {
            get => PlayerPrefs.GetInt(PieceMirrorKey, 1) != 0;
            set => PlayerPrefs.SetInt(PieceMirrorKey, value ? 1 : 0);
        }

        /// <summary>What the inspector shows of a piece: its definition, its side layers and the findings of the piece built again as it is. Null for another object.</summary>
        private PieceView PieceViewOf(string assetPath)
        {
            var definition = PieceDefinition(assetPath);
            if (definition == null)
                return null;
            var key = OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath) + "|" + assetPath;
            if (pieceViews.TryGetValue(key, out var view))
                return view;
            view = new PieceView { Definition = definition };
            if (!definition.IsReadOnly && definition.Mouths.Count > 0)
            {
                var mainSli = ReadInstalledFile(definition.ProfilePath);
                if (mainSli == null)
                    view.Problem = Loc.T("roadpiece.profile_missing", ("path", definition.ProfilePath));
                else
                {
                    view.Layers = OmsiRoadPieceEditing.MouthSideLayers(definition, mainSli);
                    var model = OmsiRoadPieceEditing.BuildStored(definition, ReadInstalledFile);
                    if (model == null)
                        view.Problem = Loc.T("roadpiece.profile_missing", ("path", definition.Mouths[0].ProfilePath));
                    else if (!model.IsBuilt)
                        view.Problem = string.Join(" ", model.Errors);
                    else
                    {
                        view.Warnings.AddRange(model.Warnings);
                        view.Model = model;
                    }
                }
            }
            pieceViews[key] = view;
            return view;
        }

        private static IEnumerable<OmsiRoadPieceCorner> CornersOf(OmsiRoadPieceDefinition definition, bool upstream, bool downstream)
        {
            if (definition.Mouths.Count == 0)
                yield break;
            if (upstream)
                yield return definition.Mouths[0].Upstream;
            if (downstream)
                yield return definition.Mouths[0].Downstream;
        }

        private static IEnumerable<OmsiRoadPieceLayerSettings> LayerSettingsOf(OmsiRoadPieceDefinition definition, bool upstream, bool downstream)
        {
            if (definition.Mouths.Count == 0)
                yield break;
            if (upstream)
                yield return definition.Mouths[0].UpstreamLayers;
            if (downstream)
                yield return definition.Mouths[0].DownstreamLayers;
        }

        /// <summary>Gives a layer a behaviour at a corner; the default (with no setback) takes the choice away again.</summary>
        private void SetLayerBehaviour(OmsiRoadPieceDefinition definition, OmsiRoadPieceLayerSettings settings, int index, OmsiLayerBehaviour behaviour, double setback)
        {
            var sli = ReadInstalledFile(definition.ProfilePath);
            var layer = sli == null ? null : OmsiRoadPieceEditing.MouthSideLayers(definition, sli).Find(candidate => candidate.Index == index);
            if (layer == null)
                throw new ArgumentException(Loc.T("roadpiece.layer_not_on_side", ("index", index)));
            if (behaviour == layer.Behaviour && setback <= 0.0)
            {
                settings.Overrides.Behaviours.Remove(index);
                settings.Overrides.Setbacks.Remove(index);
                settings.Fingerprints.Remove(index);
            }
            else
                settings.Set(layer, behaviour, behaviour == OmsiLayerBehaviour.ContinuesAcross ? Math.Max(0.0, setback) : 0.0);
        }

        // ---- Changing a piece ----

        /// <summary>
        /// Makes the piece again with a change, as one undo step. Stays as it is, with the reason in the status line, when the change cannot be
        /// built, would move the end of the arm the side road is joined to, or touches rules, tracks or station links on paths the piece loses.
        /// </summary>
        private void ApplyPieceChange(OmsiTileSummary tile, OmsiObjectRecord item, Action<OmsiRoadPieceDefinition> change, string description)
        {
            if (currentSummary == null || item == null)
                return;
            if (!CanEditObjects || !CanEdit)
            {
                SetStatus(ReadOnlyMessage("readonly.action.edit_it"));
                return;
            }
            var stored = PieceDefinition(item.AssetPath);
            if (stored == null)
                return;
            OmsiRoadPieceEdit edit;
            try
            {
                edit = OmsiRoadPieceEditing.Plan(stored, change, ReadInstalledFile);
            }
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException || exception is FormatException)
            {
                Debug.LogException(exception);
                SetStatusT("roadpiece.status.refused", ("id", item.Id), ("reason", exception.Message));
                RenderInspector();
                return;
            }
            if (!edit.CanApply)
            {
                if (edit.Problem != null)
                    SetStatusT("roadpiece.status.refused", ("id", item.Id), ("reason", PieceEditProblemText(edit)));
                else
                    SetStatusT("roadpiece.status.port_moved", ("id", item.Id), ("shift", edit.PortShiftMeters));
                RenderInspector();
                return;
            }
            OmsiRoadPieceRebuildResult result;
            try
            {
                result = session.RebuildRoadPiece(currentSummary, tile, item, edit.Model, currentProjectName);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                RefreshAfterChange(null);
                SetStatusT("roadpiece.status.failed", ("id", item.Id), ("reason", exception.Message));
                return;
            }
            if (!result.Succeeded)
            {
                SetStatusT("roadpiece.status.blocked", ("id", item.Id), ("reasons", string.Join("; ", result.Blockers)));
                RenderInspector();
                return;
            }
            ForgetPiecePlans();
            RememberMadeObject(OmsiObjectOutlineCatalog.InstallationRootOfMap(currentSummary.RootPath), result.Written);
            // The piece has a new object file, whose outline the map does not have yet (the selection frame needs it).
            EnsureOutline(item.AssetPath);
            PushSteps(new List<object> { result.Change }, description);
            var notes = new List<string>(result.Warnings);
            notes.AddRange(edit.Warnings);
            SetStatusT("roadpiece.status.changed", ("id", item.Id), ("hasWarning", notes.Count > 0 ? "yes" : "no"), ("warning", notes.Count > 0 ? notes[0] : string.Empty));
        }

        /// <summary>Why a change was refused, in the interface language; the findings of the layout itself come from the OMSI module in English.</summary>
        private static string PieceEditProblemText(OmsiRoadPieceEdit edit)
        {
            switch (edit.ProblemKind)
            {
                case OmsiRoadPieceProblem.ReadOnly: return Loc.T("roadpiece.problem.readonly");
                case OmsiRoadPieceProblem.NoMouth: return Loc.T("roadpiece.problem.no_mouth");
                case OmsiRoadPieceProblem.ProfileMissing: return Loc.T("roadpiece.profile_missing", ("path", edit.ProblemDetail));
                case OmsiRoadPieceProblem.CannotLayOut: return Loc.T("roadpiece.problem.cannot_lay_out", ("detail", edit.ProblemDetail));
                default: return edit.ProblemDetail.Length > 0 ? edit.ProblemDetail : edit.Problem;
            }
        }

        // ---- The group ----

        private static void AddPieceNote(VisualElement parent, string text, bool muted)
        {
            var label = new Label(text);
            label.AddToClassList(muted ? "muted" : "inspector-edit-name");
            label.AddToClassList("inspector-edit-hint");
            label.AddToClassList("inspector-note-whole");
            parent.Add(label);
        }

        private static string PieceKindName(OmsiLayerKind kind)
        {
            switch (kind)
            {
                case OmsiLayerKind.Carriageway: return Loc.T("roadpiece.layerkind.carriageway");
                case OmsiLayerKind.Kerb: return Loc.T("roadpiece.layerkind.kerb");
                case OmsiLayerKind.Sidewalk: return Loc.T("roadpiece.layerkind.sidewalk");
                case OmsiLayerKind.CyclePath: return Loc.T("roadpiece.layerkind.cycle");
                case OmsiLayerKind.Verge: return Loc.T("roadpiece.layerkind.verge");
                case OmsiLayerKind.Hedge: return Loc.T("roadpiece.layerkind.hedge");
                case OmsiLayerKind.Median: return Loc.T("roadpiece.layerkind.median");
                case OmsiLayerKind.Shoulder: return Loc.T("roadpiece.layerkind.shoulder");
                case OmsiLayerKind.Parking: return Loc.T("roadpiece.layerkind.parking");
                case OmsiLayerKind.Rail: return Loc.T("roadpiece.layerkind.rail");
                case OmsiLayerKind.Upright: return Loc.T("roadpiece.layerkind.upright");
                default: return Loc.T("roadpiece.layerkind.other");
            }
        }

        private static readonly OmsiLayerKind[] PieceKinds =
        {
            OmsiLayerKind.Carriageway, OmsiLayerKind.Kerb, OmsiLayerKind.Sidewalk, OmsiLayerKind.CyclePath, OmsiLayerKind.Verge, OmsiLayerKind.Hedge, OmsiLayerKind.Median,
            OmsiLayerKind.Shoulder, OmsiLayerKind.Parking, OmsiLayerKind.Rail, OmsiLayerKind.Upright, OmsiLayerKind.Other
        };

        private static string PieceBehaviourName(OmsiLayerBehaviour behaviour)
        {
            switch (behaviour)
            {
                case OmsiLayerBehaviour.ContinuesAcross: return Loc.T("roadpiece.behaviour.across");
                case OmsiLayerBehaviour.FollowsCorner: return Loc.T("roadpiece.behaviour.follows");
                default: return Loc.T("roadpiece.behaviour.ends");
            }
        }

        private static readonly OmsiLayerBehaviour[] PieceBehaviours = { OmsiLayerBehaviour.EndsAtCorner, OmsiLayerBehaviour.ContinuesAcross, OmsiLayerBehaviour.FollowsCorner };

        /// <summary>The fields of a number: Enter or leaving the field applies it, as long as it differs from what the piece holds now.</summary>
        private void HookPieceNumber(TextField field, string name, Func<double> current, Action<double> apply)
        {
            void Commit()
            {
                if (!TryParseField(field, name, out var value) || Math.Abs(value - current()) < 1e-9)
                    return;
                apply(value);
            }

            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter)
                    return;
                Commit();
                evt.StopPropagation();
            });
            field.RegisterCallback<BlurEvent>(_ => Commit());
        }

        /// <summary>The inspector's group for a placed road piece: the findings, the corners and the side layers; nothing for another object.</summary>
        private void AddPieceGroup(VisualElement editor, OmsiTileSummary tile, OmsiObjectRecord item)
        {
            var view = PieceViewOf(item.AssetPath);
            if (view == null)
                return;
            var definition = view.Definition;
            var canEdit = CanEditObjects && CanEdit && !definition.IsReadOnly && view.Problem == null;
            AddInspectorGroup(editor, "piece", Loc.T("roadpiece.group"), true, body =>
            {
                if (definition.Mouths.Count == 0)
                {
                    AddPieceNote(body, Loc.T("roadpiece.unreadable"), true);
                    return;
                }
                var mouth = definition.Mouths[0];
                AddPieceNote(body, Loc.T("roadpiece.summary", ("side", mouth.Side == OmsiRoadPieceSide.Left ? "left" : "right"), ("station", mouth.Station), ("angle", mouth.AngleDegrees),
                    ("length", definition.Length), ("profile", Path.GetFileNameWithoutExtension(mouth.ProfilePath))), false);
                if (definition.IsReadOnly)
                {
                    AddPieceNote(body, Loc.T("roadpiece.readonly"), true);
                    return;
                }
                if (view.Problem != null)
                {
                    AddPieceFinding(body, view.Problem, true);
                    return;
                }
                AddPieceNote(body, Loc.T("roadpiece.fixed_note"), true);
                AddPieceAngle(body, tile, item, mouth.AngleDegrees, canEdit);
                AddPieceStation(body, tile, item, mouth.Station, canEdit);

                var corners = UpperLabel("roadpiece.corners");
                corners.AddToClassList("inspector-section-heading");
                body.Add(corners);
                var mirror = new Toggle { value = PieceMirror };
                LocBindings.Text(mirror, "roadpiece.mirror");
                LocBindings.Tooltip(mirror, "roadpiece.mirror.tooltip");
                mirror.AddToClassList("panel-toggle");
                mirror.SetEnabled(canEdit);
                mirror.RegisterValueChangedCallback(change => PieceMirror = change.newValue);
                body.Add(mirror);
                AddPieceCorner(body, tile, item, true, canEdit);
                AddPieceCorner(body, tile, item, false, canEdit);

                if (view.Layers.Count > 0)
                {
                    var layers = UpperLabel("roadpiece.layers");
                    layers.AddToClassList("inspector-section-heading");
                    body.Add(layers);
                    foreach (var layer in view.Layers)
                        AddPieceLayer(body, tile, item, layer, canEdit);
                }

                // Whether the roads joined to the piece still meet it; they may have been changed after it was built (not cached: the map changes).
                // Known limit: only splines of the piece's own tile are checked; a road joined across a tile edge is not.
                var ports = view.Model != null ? OmsiRoadPieceEditing.CheckPorts(view.Model, item, tile.Splines) : new List<OmsiRoadPiecePortMismatch>();
                var findings = UpperLabel("roadpiece.warnings", ("count", view.Warnings.Count + ports.Count));
                findings.AddToClassList("inspector-section-heading");
                body.Add(findings);
                foreach (var port in ports)
                    AddPieceFinding(body, Loc.T("roadpiece.port_off", ("where", port.ConnectionIndex == 0 ? "start" : port.ConnectionIndex == 1 ? "end" : "port"),
                        ("offset", port.OffsetMeters), ("turn", port.TurnDegrees), ("height", port.HeightMeters)), false);
                if (view.Warnings.Count == 0 && ports.Count == 0)
                {
                    var none = LocBindings.NewLabel("roadpiece.warnings.none");
                    none.AddToClassList("piece-ok");
                    none.AddToClassList("inspector-edit-hint");
                    body.Add(none);
                }
                foreach (var warning in view.Warnings)
                    AddPieceFinding(body, warning, false);
            });
            if (!canEdit)
                return;
            var reset = new Button(() => ApplyPieceChange(tile, item, ResetPiece, Loc.T("roadpiece.step.reset", ("id", item.Id))));
            LocBindings.Text(reset, "roadpiece.reset");
            LocBindings.Tooltip(reset, "roadpiece.reset.tooltip");
            reset.AddToClassList("map-control-button");
            reset.AddToClassList("inspector-edit-apply");
            inspectorActions.Add(reset);
        }

        /// <summary>Corners and layers back to what a new piece has; the mouth's place, angle and arm stay.</summary>
        private static void ResetPiece(OmsiRoadPieceDefinition definition)
        {
            foreach (var corner in CornersOf(definition, true, true))
            {
                corner.Radius = OmsiRoadPieceCorner.DefaultRadius;
                corner.Flare = 0.0;
                corner.Kind = OmsiRoadPieceCornerKind.Kerb;
            }
            foreach (var settings in LayerSettingsOf(definition, true, true))
            {
                settings.Overrides.Behaviours.Clear();
                settings.Overrides.Setbacks.Clear();
                settings.Fingerprints.Clear();
            }
            definition.MainKinds.Kinds.Clear();
        }

        private static void AddPieceFinding(VisualElement parent, string text, bool error)
        {
            var card = new VisualElement();
            card.AddToClassList("road-window-notice");
            card.EnableInClassList("road-window-notice-error", error);
            var label = new Label((error ? "✖ " : "! ") + text);
            label.AddToClassList("inspector-edit-name");
            label.AddToClassList("piece-finding-text");
            card.Add(label);
            parent.Add(card);
        }

        private void AddPieceCorner(VisualElement body, OmsiTileSummary tile, OmsiObjectRecord item, bool upstream, bool canEdit)
        {
            var definition = PieceDefinition(item.AssetPath);
            var corner = upstream ? definition.Mouths[0].Upstream : definition.Mouths[0].Downstream;
            var title = upstream ? LocBindings.NewLabel("roadpiece.corner.up") : LocBindings.NewLabel("roadpiece.corner.down");
            title.AddToClassList("inspector-edit-name");
            title.AddToClassList("piece-corner-title");
            body.Add(title);
            var fields = AddEditRow(body, ("roadpiece.field.radius", corner.Radius), ("roadpiece.field.flare", corner.Flare));
            LocBindings.TitledTooltip(fields[0], "roadpiece.field.radius", "roadpiece.field.radius.tooltip");
            LocBindings.TitledTooltip(fields[1], "roadpiece.field.flare", "roadpiece.field.flare.tooltip");
            double Current(bool radius)
            {
                var now = PieceDefinition(item.AssetPath);
                var which = upstream ? now.Mouths[0].Upstream : now.Mouths[0].Downstream;
                return radius ? which.Radius : which.Flare;
            }

            fields[0].SetEnabled(canEdit);
            fields[1].SetEnabled(canEdit);
            HookPieceNumber(fields[0], Loc.T("roadpiece.field.radius"), () => Current(true), value => ApplyPieceChange(tile, item, changed =>
            {
                foreach (var each in CornersOf(changed, upstream || PieceMirror, !upstream || PieceMirror))
                    each.Radius = value;
            }, Loc.T("roadpiece.step.corner_radius", ("id", item.Id))));
            HookPieceNumber(fields[1], Loc.T("roadpiece.field.flare"), () => Current(false), value => ApplyPieceChange(tile, item, changed =>
            {
                foreach (var each in CornersOf(changed, upstream || PieceMirror, !upstream || PieceMirror))
                    each.Flare = value;
            }, Loc.T("roadpiece.step.corner_flare", ("id", item.Id))));

            var kinds = new List<string> { Loc.T("roadpiece.kind.kerb"), Loc.T("roadpiece.kind.flat"), Loc.T("roadpiece.kind.taper") };
            var kind = new DropdownField(kinds, (int)corner.Kind);
            LocBindings.Text(kind, "roadpiece.field.kind");
            LocBindings.TitledTooltip(kind, "roadpiece.field.kind", "roadpiece.field.kind.tooltip");
            kind.AddToClassList("road-prop-dropdown");
            kind.AddToClassList("inspector-edit-field");
            kind.SetEnabled(canEdit);
            kind.RegisterValueChangedCallback(_ =>
            {
                var chosen = (OmsiRoadPieceCornerKind)Mathf.Clamp(kind.index, 0, 2);
                if (PieceDefinition(item.AssetPath) is OmsiRoadPieceDefinition now && (upstream ? now.Mouths[0].Upstream : now.Mouths[0].Downstream).Kind == chosen)
                    return;
                ApplyPieceChange(tile, item, changed =>
                {
                    foreach (var each in CornersOf(changed, upstream || PieceMirror, !upstream || PieceMirror))
                        each.Kind = chosen;
                }, Loc.T("roadpiece.step.corner_kind", ("id", item.Id)));
            });
            body.Add(kind);
        }

        private void AddPieceLayer(VisualElement body, OmsiTileSummary tile, OmsiObjectRecord item, OmsiCrossSectionLayer layer, bool canEdit)
        {
            var definition = PieceDefinition(item.AssetPath);
            var heading = new Label(Loc.T("roadpiece.layer.line", ("kind", PieceKindName(layer.Kind)), ("hasWidth", Math.Abs(layer.Width) > 0.005 ? "yes" : "no"), ("width", Math.Abs(layer.Width)), ("index", layer.Index)));
            heading.AddToClassList("inspector-edit-name");
            heading.AddToClassList("piece-layer-title");
            body.Add(heading);
            if (layer.Warning != null)
                AddPieceNote(body, layer.Warning, true);

            // The user's kind of the layer, or the one the profile shows.
            var kindChoices = new List<string> { Loc.T("roadpiece.kind.auto") };
            foreach (var each in PieceKinds)
                kindChoices.Add(PieceKindName(each));
            var chosenKind = definition.MainKinds.Kinds.TryGetValue(layer.Index, out var userKind) ? Array.IndexOf(PieceKinds, userKind) + 1 : 0;
            var kindField = new DropdownField(kindChoices, Math.Max(0, chosenKind));
            LocBindings.Text(kindField, "roadpiece.field.layer_kind");
            LocBindings.TitledTooltip(kindField, "roadpiece.field.layer_kind", "roadpiece.field.layer_kind.tooltip");
            kindField.AddToClassList("road-prop-dropdown");
            kindField.AddToClassList("inspector-edit-field");
            kindField.SetEnabled(canEdit);
            kindField.RegisterValueChangedCallback(_ =>
            {
                var index = kindField.index;
                var now = PieceDefinition(item.AssetPath);
                if (now == null)
                    return;
                var heldKind = now.MainKinds.Kinds.TryGetValue(layer.Index, out var nowKind) ? Array.IndexOf(PieceKinds, nowKind) + 1 : 0;
                if (index == Math.Max(0, heldKind))
                    return;
                ApplyPieceChange(tile, item, changed =>
                {
                    if (index <= 0)
                        changed.MainKinds.Kinds.Remove(layer.Index);
                    else
                        changed.MainKinds.SetKind(layer.Index, PieceKinds[index - 1]);
                }, Loc.T("roadpiece.step.layer_kind", ("id", item.Id)));
            });
            body.Add(kindField);

            AddPieceBehaviour(body, tile, item, layer, true, canEdit);
            AddPieceBehaviour(body, tile, item, layer, false, canEdit);
        }

        private void AddPieceBehaviour(VisualElement body, OmsiTileSummary tile, OmsiObjectRecord item, OmsiCrossSectionLayer layer, bool upstream, bool canEdit)
        {
            var definition = PieceDefinition(item.AssetPath);
            var settings = upstream ? definition.Mouths[0].UpstreamLayers : definition.Mouths[0].DownstreamLayers;
            var behaviour = settings.Overrides.Behaviours.TryGetValue(layer.Index, out var chosen) ? chosen : layer.Behaviour;
            var setback = settings.Overrides.Setbacks.TryGetValue(layer.Index, out var back) ? back : 0.0;
            var changedFromDefault = settings.Overrides.Behaviours.ContainsKey(layer.Index);
            var row = new VisualElement();
            row.AddToClassList("inspector-edit-row");
            var choices = new List<string>();
            foreach (var each in PieceBehaviours)
                choices.Add(PieceBehaviourName(each));
            var dropdown = new DropdownField(choices, Array.IndexOf(PieceBehaviours, behaviour));
            if (upstream)
                LocBindings.Text(dropdown, "roadpiece.corner.up");
            else
                LocBindings.Text(dropdown, "roadpiece.corner.down");
            LocBindings.TitledTooltip(dropdown, "roadpiece.field.behaviour", "roadpiece.field.behaviour.tooltip");
            dropdown.AddToClassList("road-prop-dropdown");
            dropdown.AddToClassList("inspector-edit-field");
            dropdown.EnableInClassList("piece-changed", changedFromDefault);
            dropdown.SetEnabled(canEdit);
            row.Add(dropdown);
            void Apply(OmsiLayerBehaviour next, double nextSetback)
            {
                ApplyPieceChange(tile, item, changed =>
                {
                    foreach (var each in LayerSettingsOf(changed, upstream || PieceMirror, !upstream || PieceMirror))
                        SetLayerBehaviour(changed, each, layer.Index, next, nextSetback);
                }, Loc.T("roadpiece.step.layer_behaviour", ("id", item.Id)));
            }

            // What the piece holds now, not what it held when the row was drawn (an undo or another change may have come in between).
            OmsiLayerBehaviour CurrentBehaviour(out double currentSetback)
            {
                currentSetback = 0.0;
                var now = PieceDefinition(item.AssetPath);
                if (now == null || now.Mouths.Count == 0)
                    return layer.Behaviour;
                var held = upstream ? now.Mouths[0].UpstreamLayers : now.Mouths[0].DownstreamLayers;
                if (held.Overrides.Setbacks.TryGetValue(layer.Index, out var heldSetback))
                    currentSetback = heldSetback;
                return held.Overrides.Behaviours.TryGetValue(layer.Index, out var heldBehaviour) ? heldBehaviour : layer.Behaviour;
            }

            dropdown.RegisterValueChangedCallback(_ =>
            {
                var next = PieceBehaviours[Mathf.Clamp(dropdown.index, 0, PieceBehaviours.Length - 1)];
                if (next != CurrentBehaviour(out var currentSetback))
                    Apply(next, next == OmsiLayerBehaviour.ContinuesAcross ? currentSetback : 0.0);
            });
            if (behaviour == OmsiLayerBehaviour.ContinuesAcross)
            {
                var field = AddEditField(row, "roadpiece.field.setback", setback);
                LocBindings.TitledTooltip(field, "roadpiece.field.setback", "roadpiece.field.setback.tooltip");
                field.SetEnabled(canEdit);
                HookPieceNumber(field, Loc.T("roadpiece.field.setback"), () =>
                {
                    CurrentBehaviour(out var currentSetback);
                    return currentSetback;
                }, value => Apply(OmsiLayerBehaviour.ContinuesAcross, value));
            }
            body.Add(row);
        }
    }
}
