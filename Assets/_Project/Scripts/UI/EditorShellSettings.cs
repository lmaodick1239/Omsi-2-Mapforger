using System;
using System.Collections.Generic;
using System.Linq;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>Settings apply immediately and are kept for the next start.</summary>
    public sealed partial class EditorShellBootstrap
    {
        private ModalDialog settingsDialog;
        private EditorKeybinds editorKeybinds;
        private EditorKeybinds keybinds => editorKeybinds ?? (editorKeybinds = new EditorKeybinds());
        private readonly Dictionary<EditorKeybindAction, Button> keybindButtons = new Dictionary<EditorKeybindAction, Button>();
        private EditorKeybindAction? capturingKeybind;
        private int lastKeybindCaptureFrame = -10;
        private VisualElement languageSlot;
        private DropdownField languageDropdown;
        private List<LocaleInfo> languageChoices = new List<LocaleInfo>();
        private const string HideDlcKey = "Mapforge.HideDlcObjects";
        private Toggle hideDlcToggle;
        private Label hideDlcHint;
        private const string CameraFreeLookKey = "Mapforge.CameraFreeLook";
        private Button cameraModeButton;
        private Toggle freeLookCameraToggle;

        private void CreateCameraModeButton()
        {
            if (mapCanvas == null)
                return;
            mapCanvas.FreeLookCamera = PlayerPrefs.GetInt(CameraFreeLookKey, 1) != 0;
            var parent = view3DButton?.parent;
            if (parent != null)
            {
                cameraModeButton = new Button(() => SetFreeLookCamera(!mapCanvas.FreeLookCamera))
                {
                    name = "camera-mode-button"
                };
                foreach (var className in view3DButton.GetClasses())
                    cameraModeButton.AddToClassList(className);
                parent.Insert(parent.IndexOf(view3DButton) + 1, cameraModeButton);
            }
            RefreshCameraModeControls();
        }

        private void SetFreeLookCamera(bool freeLook)
        {
            if (mapCanvas == null)
                return;
            mapCanvas.FreeLookCamera = freeLook;
            PlayerPrefs.SetInt(CameraFreeLookKey, freeLook ? 1 : 0);
            PlayerPrefs.Save();
            RefreshCameraModeControls();
        }

        private void RefreshCameraModeControls()
        {
            var freeLook = mapCanvas == null || mapCanvas.FreeLookCamera;
            freeLookCameraToggle?.SetValueWithoutNotify(freeLook);
            if (cameraModeButton == null)
                return;
            cameraModeButton.style.display = mapCanvas != null && mapCanvas.ThreeDimensional ? DisplayStyle.Flex : DisplayStyle.None;
            cameraModeButton.EnableInClassList("view-control-active", freeLook);
            LocBindings.Text(cameraModeButton, freeLook ? "settings.camera_mode.fps" : "settings.camera_mode.orbit"); // i18n:keys
            LocBindings.Tooltip(cameraModeButton, freeLook ? "settings.camera_mode.fps.tooltip" : "settings.camera_mode.orbit.tooltip"); // i18n:keys
        }

        /// <summary>Whether the lists of objects and road types leave out what belongs to a DLC (kept under the key the object menu used).</summary>
        private bool HideDlcContent => PlayerPrefs.GetInt(HideDlcKey, 0) != 0;

        private PanelSettings interfacePanelSettings;
        private float configuredInterfaceScale = 1f;
        private EditorShellScale.Result? interfaceScaleResult;
        private int interfaceScaleWindowWidth;
        private DropdownField interfaceSizeDropdown;
        private PopupField<int> visibilityRadiusDropdown;
        private int visibilityRadiusTiles = TileVisibilitySettings.DefaultRadiusTiles;
        private bool visibilityLimitTopDown;
        private PopupField<float> objectZoomThresholdDropdown;
        private float objectZoomThresholdMpp = ObjectLoadingSettings.DefaultZoomThresholdMetersPerPixel;
        private bool objectLoadVisibleOnly = ObjectLoadingSettings.DefaultLoadVisibleOnly;
        private PopupField<int> objectTextureSizeDropdown;
        private int objectMaxTextureSize = ObjectLoadingSettings.DefaultMaxTextureSize;

        /// <summary>Calculates and sets the panel scale (Windows dpi, "Interface size", default factor, window limit).</summary>
        private void ApplyInterfaceScale()
        {
            if (interfacePanelSettings == null)
                return;
            interfaceScaleArguments = interfaceScaleArguments ?? Environment.GetCommandLineArgs();
            interfaceScaleResult = EditorShellScale.Apply(interfacePanelSettings, configuredInterfaceScale, interfaceScaleArguments, interfaceScaleResult);
            interfaceScaleWindowWidth = Screen.width;
            interfaceScaleDpi = Screen.dpi;
        }

        private string[] interfaceScaleArguments;
        private float interfaceScaleDpi;

        /// <summary>The window limit depends on the width and the factor on the dpi: calculate again when either changed (the window moved to another screen).</summary>
        private void KeepInterfaceScaleForWindow()
        {
            if (interfacePanelSettings != null && EditorShellScale.NeedsRecalculation(interfaceScaleWindowWidth, interfaceScaleDpi, Screen.width, Screen.dpi))
                ApplyInterfaceScale();
        }

        /// <summary>The choice as a plain number: the drop-down field did not show a trailing " %", so the unit stands in the label.</summary>
        private static string PercentText(int percent)
        {
            return percent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private void SetUpInterfaceSizeSetting(VisualElement root)
        {
            var slot = root.Q<VisualElement>("settings-interface-size-list");
            if (slot == null)
                return;
            interfaceSizeDropdown = new DropdownField();
            interfaceSizeDropdown.AddToClassList("new-map-dropdown");
            interfaceSizeDropdown.AddToClassList("settings-dropdown");
            var choices = new List<string>();
            for (var percent = EditorShellScale.MinUserPercent; percent <= EditorShellScale.MaxUserPercent; percent += EditorShellScale.UserPercentStep)
                choices.Add(PercentText(percent));
            interfaceSizeDropdown.choices = choices;
            interfaceSizeDropdown.SetValueWithoutNotify(PercentText(EditorShellScale.LoadUserPercent()));
            interfaceSizeDropdown.RegisterValueChangedCallback(_ =>
            {
                var index = interfaceSizeDropdown.index;
                if (index < 0 || index >= choices.Count)
                    return;
                EditorShellScale.SaveUserPercent(EditorShellScale.MinUserPercent + index * EditorShellScale.UserPercentStep);
                ApplyInterfaceScale();
            });
            slot.Add(interfaceSizeDropdown);
            LocBindings.Tooltip(slot, "settings.interface_size.tooltip");
            LocBindings.Text(root.Q<Label>("settings-interface-size-label"), "settings.interface_size.label");
            LocBindings.Text(root.Q<Label>("settings-interface-size-hint"), "settings.interface_size.hint");
        }

        private void SetUpSettings(VisualElement root)
        {
            // Only a primary button: Close. Esc closes it all the same; the choices apply at once, so there is nothing to discard.
            settingsDialog = NewDialog(new DialogOptions
            {
                Name = "settings-dialog",
                TitleKey = "settings.title",
                Width = DialogWidth.Standard,
                Buttons = new[] { new DialogButton { TextKey = "settings.close", Role = DialogButtonRole.Primary, Name = "settings-close-button", Clicked = CancelKeybindCapture } },
                Closed = CancelKeybindCapture
            });
            var tabs = new VisualElement { name = "settings-tabs" };
            tabs.AddToClassList("panel-tabs");
            settingsDialog.Body.Add(tabs);
            var body = new VisualElement { name = "settings-general" };
            settingsDialog.Body.Add(body);
            var keybindView = new VisualElement { name = "settings-keybinds" };
            settingsDialog.Body.Add(keybindView);
            var generalTab = new Button { name = "settings-general-tab" };
            var keybindTab = new Button { name = "settings-keybinds-tab" };
            generalTab.AddToClassList("panel-tab");
            keybindTab.AddToClassList("panel-tab");
            LocBindings.Text(generalTab, "settings.section.general");
            LocBindings.Text(keybindTab, "settings.keybinds.tab");
            tabs.Add(generalTab);
            tabs.Add(keybindTab);
            void SelectTab(bool showKeybinds)
            {
                CancelKeybindCapture();
                body.style.display = showKeybinds ? DisplayStyle.None : DisplayStyle.Flex;
                keybindView.style.display = showKeybinds ? DisplayStyle.Flex : DisplayStyle.None;
                generalTab.EnableInClassList("panel-tab-active", !showKeybinds);
                keybindTab.EnableInClassList("panel-tab-active", showKeybinds);
            }
            generalTab.clicked += () => SelectTab(false);
            keybindTab.clicked += () => SelectTab(true);
            SetUpKeybindSettings(keybindView);
            SelectTab(false);
            // The shell handles Esc in the trickle phase before the dialog sees it.
            root.RegisterCallback<KeyDownEvent>(evt => TryCaptureKeybind(evt), TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationCancelEvent>(GuardKeybindNavigation, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationSubmitEvent>(GuardKeybindNavigation, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationMoveEvent>(GuardKeybindNavigation, TrickleDown.TrickleDown);
            SettingsHeading(body, "settings-general-heading", "settings.section.general");
            languageSlot = SettingsDropdownRow(body, "settings-language-label", "settings.language.label", "settings-language-list");
            SettingsHint(body, "settings-language-hint", "settings.language.hint");
            SettingsDropdownRow(body, "settings-interface-size-label", "settings.interface_size.label", "settings-interface-size-list");
            SettingsHint(body, "settings-interface-size-hint", "settings.interface_size.hint");
            freeLookCameraToggle = new Toggle { name = "settings-camera-free-look" };
            freeLookCameraToggle.AddToClassList("form-toggle");
            LocBindings.Text(freeLookCameraToggle, "settings.camera_free_look");
            freeLookCameraToggle.SetValueWithoutNotify(mapCanvas == null || mapCanvas.FreeLookCamera);
            freeLookCameraToggle.RegisterValueChangedCallback(change => SetFreeLookCamera(change.newValue));
            body.Add(freeLookCameraToggle);
            var edgeToggle = new Toggle { name = "settings-inspector-edge" };
            edgeToggle.AddToClassList("form-toggle");
            body.Add(edgeToggle);
            var visibilityRadiusSlot = SettingsDropdownRow(body, "settings-visibility-radius-label", "settings.visibility_radius.label", "settings-visibility-radius-list");
            var topDownToggle = new Toggle { name = "settings-visibility-limit-2d" };
            topDownToggle.AddToClassList("form-toggle");
            body.Add(topDownToggle);
            var objectVisibleOnlyToggle = new Toggle { name = "settings-object-visible-only" };
            objectVisibleOnlyToggle.AddToClassList("form-toggle");
            body.Add(objectVisibleOnlyToggle);
            var objectZoomSlot = SettingsDropdownRow(body, "settings-object-zoom-label", "settings.object_zoom_threshold.label", "settings-object-zoom-list");
            var objectTexSizeSlot = SettingsDropdownRow(body, "settings-object-tex-size-label", "settings.object_texture_size.label", "settings-object-tex-size-list");
            SettingsHeading(body, "settings-content-heading", "settings.section.content");
            var dlcToggle = new Toggle { name = "settings-hide-dlc" };
            dlcToggle.AddToClassList("form-toggle");
            body.Add(dlcToggle);
            var dlcHint = new Label { name = "settings-hide-dlc-hint" };
            dlcHint.AddToClassList("popup-description");
            body.Add(dlcHint);
            var foldersButton = new Button { name = "content-folders-button" };
            foldersButton.AddToClassList("map-control-button");
            foldersButton.AddToClassList("settings-folders-button");
            body.Add(foldersButton);

            languageDropdown = new DropdownField();
            if (languageSlot != null)
            {
                languageDropdown.AddToClassList("new-map-dropdown");
                languageDropdown.AddToClassList("settings-dropdown");
                languageDropdown.RegisterValueChangedCallback(_ =>
                {
                    var index = languageDropdown.index;
                    if (index >= 0 && index < languageChoices.Count)
                        ChooseLanguage(languageChoices[index].Code);
                });
                languageSlot.Add(languageDropdown);
            }
            hideDlcToggle = dlcToggle;
            hideDlcHint = dlcHint;
            hideDlcToggle.SetValueWithoutNotify(HideDlcContent);
            hideDlcToggle.RegisterValueChangedCallback(change =>
            {
                PlayerPrefs.SetInt(HideDlcKey, change.newValue ? 1 : 0);
                PlayerPrefs.Save();
                ApplyHideDlc();
            });
            SetUpInterfaceSizeSetting(root);
            SetUpInspectorEdgeSetting(root);
            SetUpVisibilitySetting(visibilityRadiusSlot, topDownToggle);
            SetUpObjectLoadingSettings(objectVisibleOnlyToggle, objectZoomSlot, objectTexSizeSlot);
            var menuItem = root.Q<Button>("settings-menu-item");
            var fileMenu = root.Q<VisualElement>("file-menu");
            if (menuItem != null)
                menuItem.clicked += () =>
                {
                    HidePopup(fileMenu);
                    OpenSettings();
                };

            LocBindings.Text(menuItem, "menu.file.settings");
            LocBindings.Text(hideDlcToggle, "settings.hide_dlc");
        }

        private void SetUpKeybindSettings(VisualElement body)
        {
            SettingsHint(body, "settings-keybinds-hint", "settings.keybinds.hint");
            SettingsHeading(body, "settings-camera-heading", "settings.keybinds.camera");
            AddKeybindRow(body, EditorKeybindAction.CameraForward, "settings.keybinds.forward");
            AddKeybindRow(body, EditorKeybindAction.CameraBackward, "settings.keybinds.backward");
            AddKeybindRow(body, EditorKeybindAction.CameraLeft, "settings.keybinds.left");
            AddKeybindRow(body, EditorKeybindAction.CameraRight, "settings.keybinds.right");
            AddKeybindRow(body, EditorKeybindAction.CameraFast, "settings.keybinds.fast");
            SettingsHeading(body, "settings-tools-heading", "settings.keybinds.tools");
            foreach (var tool in EditorToolRules.All)
                AddKeybindRow(body, EditorKeybinds.ToolAction(tool), ToolKeybindLabel(tool));
            var reset = new Button(() =>
            {
                CancelKeybindCapture();
                keybinds.ResetToDefaults();
                RefreshKeybindButtons();
            }) { name = "settings-keybinds-reset" };
            reset.AddToClassList("map-control-button");
            reset.AddToClassList("settings-folders-button");
            LocBindings.Text(reset, "settings.keybinds.reset");
            body.Add(reset);
        }

        private static string ToolKeybindLabel(EditorTool tool)
        {
            switch (tool)
            {
                case EditorTool.Drag: return "settings.keybinds.tool.drag";
                case EditorTool.Move: return "settings.keybinds.tool.move";
                case EditorTool.Rotate: return "settings.keybinds.tool.rotate";
                case EditorTool.Road: return "settings.keybinds.tool.road";
                case EditorTool.Rows: return "settings.keybinds.tool.rows";
                case EditorTool.Terrain: return "settings.keybinds.tool.terrain";
                case EditorTool.Markings: return "settings.keybinds.tool.markings";
                case EditorTool.Priorities: return "settings.keybinds.tool.priorities";
                case EditorTool.Lanes: return "settings.keybinds.tool.lanes";
                case EditorTool.Signals: return "settings.keybinds.tool.signals";
                case EditorTool.Line: return "settings.keybinds.tool.line";
                default: throw new ArgumentOutOfRangeException(nameof(tool), tool, null);
            }
        }

        private void AddKeybindRow(VisualElement body, EditorKeybindAction action, string labelKey)
        {
            var row = new VisualElement();
            row.AddToClassList("dialog-row");
            var label = LocBindings.NewLabel(labelKey); // i18n:keys
            label.AddToClassList("dialog-row-text");
            row.Add(label);
            var button = new Button { name = "settings-keybind-" + action };
            button.AddToClassList("map-control-button");
            button.AddToClassList("settings-keybind-button");
            button.clicked += () =>
            {
                capturingKeybind = action;
                RefreshKeybindButtons();
                button.Focus();
            };
            keybindButtons.Add(action, button);
            row.Add(button);
            body.Add(row);
        }

        private void RefreshKeybindButtons()
        {
            foreach (var pair in keybindButtons)
            {
                var capturing = capturingKeybind == pair.Key;
                pair.Value.text = capturing ? Loc.T("settings.keybinds.capture") : EditorKeybinds.FormatKey(keybinds.GetKey(pair.Key));
                pair.Value.EnableInClassList("settings-keybind-capturing", capturing);
            }
        }

        private void CancelKeybindCapture()
        {
            capturingKeybind = null;
            RefreshKeybindButtons();
        }

        private bool TryCaptureKeybind(KeyDownEvent evt)
        {
            if (!capturingKeybind.HasValue || settingsDialog == null || !settingsDialog.IsShown)
                return false;
            lastKeybindCaptureFrame = Time.frameCount;
            var action = capturingKeybind.Value;
            if (evt.keyCode == KeyCode.Escape)
                CancelKeybindCapture();
            else if (EditorKeybinds.CanBindKey(evt.keyCode))
            {
                keybinds.SetKey(action, evt.keyCode);
                CancelKeybindCapture();
            }
            evt.StopImmediatePropagation();
            return true;
        }

        private void GuardKeybindNavigation(EventBase evt)
        {
            var captureTakesNavigation = settingsDialog != null && settingsDialog.IsShown &&
                (capturingKeybind.HasValue || Time.frameCount - lastKeybindCaptureFrame <= 1);
            if (captureTakesNavigation || CameraTakesNavigation(evt))
                evt.StopImmediatePropagation();
        }

        private void SetUpVisibilitySetting(VisualElement slot, Toggle topDownToggle)
        {
            visibilityRadiusTiles = TileVisibilitySettings.NormalizeRadius(
                PlayerPrefs.GetInt(TileVisibilitySettings.RadiusKey, TileVisibilitySettings.DefaultRadiusTiles));
            visibilityLimitTopDown = PlayerPrefs.GetInt(TileVisibilitySettings.LimitTopDownKey, 0) != 0;

            visibilityRadiusDropdown = new PopupField<int>
            {
                choices = TileVisibilitySettings.AllowedRadii.ToList(),
                formatListItemCallback = FormatVisibilityRadius
            };
            visibilityRadiusDropdown.SetValueWithoutNotify(visibilityRadiusTiles);
            visibilityRadiusDropdown.AddToClassList("new-map-dropdown");
            visibilityRadiusDropdown.AddToClassList("settings-dropdown");
            RefreshVisibilityRadiusChoices();
            visibilityRadiusDropdown.RegisterValueChangedCallback(change =>
            {
                if (visibilityRadiusTiles == change.newValue)
                    return;
                visibilityRadiusTiles = change.newValue;
                PlayerPrefs.SetInt(TileVisibilitySettings.RadiusKey, visibilityRadiusTiles);
                PlayerPrefs.Save();
                ApplyVisibilityLimit();
            });
            slot.Add(visibilityRadiusDropdown);
            LocBindings.Tooltip(slot.parent, "settings.visibility_radius.hint");

            topDownToggle.SetValueWithoutNotify(visibilityLimitTopDown);
            topDownToggle.RegisterValueChangedCallback(change =>
            {
                visibilityLimitTopDown = change.newValue;
                PlayerPrefs.SetInt(TileVisibilitySettings.LimitTopDownKey, visibilityLimitTopDown ? 1 : 0);
                PlayerPrefs.Save();
                ApplyVisibilityLimit();
            });
            LocBindings.Text(topDownToggle, "settings.visibility_limit_2d");
        }

        private void SetUpObjectLoadingSettings(Toggle visibleOnlyToggle, VisualElement zoomSlot, VisualElement texSizeSlot)
        {
            objectLoadVisibleOnly = PlayerPrefs.GetInt(ObjectLoadingSettings.LoadVisibleOnlyKey, ObjectLoadingSettings.DefaultLoadVisibleOnly ? 1 : 0) != 0;
            objectZoomThresholdMpp = ObjectLoadingSettings.NormalizeZoomThreshold(
                PlayerPrefs.GetFloat(ObjectLoadingSettings.ZoomThresholdKey, ObjectLoadingSettings.DefaultZoomThresholdMetersPerPixel));
            objectMaxTextureSize = ObjectLoadingSettings.NormalizeMaxTextureSize(
                PlayerPrefs.GetInt(ObjectLoadingSettings.MaxTextureSizeKey, ObjectLoadingSettings.DefaultMaxTextureSize));

            visibleOnlyToggle.SetValueWithoutNotify(objectLoadVisibleOnly);
            visibleOnlyToggle.RegisterValueChangedCallback(change =>
            {
                objectLoadVisibleOnly = change.newValue;
                PlayerPrefs.SetInt(ObjectLoadingSettings.LoadVisibleOnlyKey, objectLoadVisibleOnly ? 1 : 0);
                PlayerPrefs.Save();
                ApplyObjectLoadingSettings();
            });
            LocBindings.Text(visibleOnlyToggle, "settings.object_visible_only");
            LocBindings.Tooltip(visibleOnlyToggle, "settings.object_visible_only.hint");

            objectZoomThresholdDropdown = new PopupField<float>
            {
                choices = ObjectLoadingSettings.AllowedZoomThresholds.ToList(),
                formatListItemCallback = FormatObjectZoomThreshold
            };
            objectZoomThresholdDropdown.SetValueWithoutNotify(objectZoomThresholdMpp);
            objectZoomThresholdDropdown.AddToClassList("new-map-dropdown");
            objectZoomThresholdDropdown.AddToClassList("settings-dropdown");
            objectZoomThresholdDropdown.RegisterValueChangedCallback(change =>
            {
                if (Math.Abs(objectZoomThresholdMpp - change.newValue) < 0.01f)
                    return;
                objectZoomThresholdMpp = change.newValue;
                PlayerPrefs.SetFloat(ObjectLoadingSettings.ZoomThresholdKey, objectZoomThresholdMpp);
                PlayerPrefs.Save();
                ApplyObjectLoadingSettings();
            });
            zoomSlot.Add(objectZoomThresholdDropdown);
            LocBindings.Tooltip(zoomSlot.parent, "settings.object_zoom_threshold.hint");

            objectTextureSizeDropdown = new PopupField<int>
            {
                choices = ObjectLoadingSettings.AllowedMaxTextureSizes.ToList(),
                formatListItemCallback = FormatObjectTextureSize,
                formatSelectedValueCallback = FormatObjectTextureSize
            };
            objectTextureSizeDropdown.SetValueWithoutNotify(objectMaxTextureSize);
            objectTextureSizeDropdown.AddToClassList("new-map-dropdown");
            objectTextureSizeDropdown.AddToClassList("settings-dropdown");
            objectTextureSizeDropdown.RegisterValueChangedCallback(change =>
            {
                if (objectMaxTextureSize == change.newValue)
                    return;
                objectMaxTextureSize = change.newValue;
                PlayerPrefs.SetInt(ObjectLoadingSettings.MaxTextureSizeKey, objectMaxTextureSize);
                PlayerPrefs.Save();
                ApplyObjectLoadingSettings();
            });
            texSizeSlot.Add(objectTextureSizeDropdown);
            LocBindings.Tooltip(texSizeSlot.parent, "settings.object_texture_size.hint");

            RefreshVisibilityRadiusChoices();
        }

        private static string FormatObjectZoomThreshold(float metersPerPixel)
        {
            if (metersPerPixel <= ObjectLoadingSettings.AlwaysLoadThreshold)
            {
                var always = Loc.T("settings.object_zoom_threshold.always");
                return string.IsNullOrEmpty(always) || always.IndexOf('<') >= 0 ? "Always" : always;
            }
            return metersPerPixel.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " m/px";
        }

        private static string FormatObjectTextureSize(int size)
        {
            return size.ToString(System.Globalization.CultureInfo.InvariantCulture) + " px";
        }

        private void ApplyObjectLoadingSettings()
        {
            if (objectRenderer == null)
                return;
            objectRenderer.LoadVisibleOnly = objectLoadVisibleOnly;
            objectRenderer.ZoomThresholdMetersPerPixel = objectZoomThresholdMpp;
            objectRenderer.MaxTextureSize = objectMaxTextureSize;
            objectRenderer.OnLoadingSettingsChanged();
        }

        private void RefreshVisibilityRadiusChoices()
        {
            // Assigning the formatter refreshes the displayed text without changing the selection.
            if (visibilityRadiusDropdown != null)
                visibilityRadiusDropdown.formatSelectedValueCallback = FormatVisibilityRadius;
            if (objectZoomThresholdDropdown != null)
                objectZoomThresholdDropdown.formatSelectedValueCallback = FormatObjectZoomThreshold;
        }

        private static string FormatVisibilityRadius(int radius)
        {
            if (radius != TileVisibilitySettings.UnlimitedRadius)
                return radius.ToString(System.Globalization.CultureInfo.InvariantCulture);

            var unlimited = Loc.T("settings.visibility_radius.unlimited");
            // Unity interprets rich text in popup labels and treats empty or slash-ended menu items as separators.
            if (string.IsNullOrEmpty(unlimited) || unlimited.IndexOf('<') >= 0 || unlimited.EndsWith("/", StringComparison.Ordinal))
                return "∞";

            // Unity removes duplicate menu labels even when the underlying values differ.
            if (TileVisibilitySettings.AllowedRadii.Any(finiteRadius => finiteRadius != TileVisibilitySettings.UnlimitedRadius
                && finiteRadius.ToString(System.Globalization.CultureInfo.InvariantCulture) == unlimited))
                unlimited += " (∞)";
            return unlimited;
        }

        private void ApplyVisibilityLimit()
        {
            mapCanvas?.SetVisibilityLimit(visibilityRadiusTiles, visibilityLimitTopDown);
            ApplyObjectLoadingSettings();
            SyncRendererVisibilityWindows();
        }

        private static void SettingsHeading(VisualElement body, string name, string key)
        {
            var heading = LocBindings.NewLabel(key); // i18n:keys
            heading.name = name;
            heading.AddToClassList("inspector-section-heading");
            heading.AddToClassList("form-indent");
            body.Add(heading);
        }

        private static void SettingsHint(VisualElement body, string name, string key)
        {
            var hint = LocBindings.NewLabel(key); // i18n:keys
            hint.name = name;
            hint.AddToClassList("popup-description");
            body.Add(hint);
        }

        /// <summary>A row with a label at the left and an empty slot for a drop-down at the right; returns the slot.</summary>
        private static VisualElement SettingsDropdownRow(VisualElement body, string labelName, string labelKey, string slotName)
        {
            var row = new VisualElement();
            row.AddToClassList("dialog-row");
            var label = LocBindings.NewLabel(labelKey); // i18n:keys
            label.name = labelName;
            label.AddToClassList("dialog-row-text");
            row.Add(label);
            var slot = new VisualElement { name = slotName };
            slot.AddToClassList("settings-language-slot");
            row.Add(slot);
            body.Add(row);
            return slot;
        }

        /// <summary>Shows the dialog with the languages that can be chosen, the one in use marked.</summary>
        private void OpenSettings()
        {
            if (settingsDialog == null || languageSlot == null)
                return;
            CancelKeybindCapture();
            languageChoices = Loc.Manager != null
                ? Loc.Manager.Languages.OrderBy(info => info.NativeName, StringComparer.CurrentCultureIgnoreCase).ToList()
                : new List<LocaleInfo>();
            languageDropdown.choices = languageChoices.Select(info => info.NativeName).ToList();
            MarkLanguage();
            RefreshVisibilityRadiusChoices();
            ShowHideDlcHint();
            contentFoldersButton?.SetEnabled(currentSummary != null); // the folders are those of the open map's installation
            settingsDialog.Show();
        }

        /// <summary>Gives the lists of objects and road types the setting and what the installation's files are known to come from.</summary>
        private void ApplyHideDlc()
        {
            if (objectsPanel != null)
                objectsPanel.HideDlc = HideDlcContent;
            roadPanel?.SetOrigins(contentOrigins, HideDlcContent);
        }

        /// <summary>Says below the switch how DLC files are told apart: from Steam's lists, or only from folders marked as DLC.</summary>
        private void ShowHideDlcHint()
        {
            if (hideDlcHint == null)
                return;
            var origin = contentOrigins == null ? Loc.T("objects.origin.reading")
                : contentOrigins.FromSteam ? contentOrigins.Description
                : Loc.T("objects.origin.no_steam", ("description", contentOrigins.Description));
            hideDlcHint.text = Loc.T("settings.hide_dlc.hint", ("origin", origin));
        }

        private void MarkLanguage()
        {
            var index = languageChoices.FindIndex(info => string.Equals(info.Code, Loc.Manager?.Language, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                languageDropdown.SetValueWithoutNotify(languageChoices[index].NativeName);
        }

        private void ChooseLanguage(string code)
        {
            if (string.Equals(code, Loc.Manager?.Language, StringComparison.OrdinalIgnoreCase))
                return;
            if (LocalizationService.Choose(code))
            {
                MarkLanguage();
                ShowHideDlcHint();
                var info = languageChoices.Find(candidate => string.Equals(candidate.Code, code, StringComparison.OrdinalIgnoreCase));
                SetStatus(Loc.T("settings.language.changed", ("language", info?.NativeName ?? code)));
            }
        }
    }
}
