using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using OmsiMapEditor.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>A selected object and the tile that holds it.</summary>
    internal sealed class MapSelectionItem
    {
        public OmsiTileSummary Tile;
        public OmsiObjectRecord Record;
    }

    /// <summary>A finished drag of an object: its new position and orientation in tile-local values.</summary>
    internal sealed class MapObjectEdit
    {
        public OmsiTileSummary Tile;
        public OmsiObjectRecord Record;
        public double LocalX;
        public double LocalY;
        public double Height;
        public double HeadingDegrees;
        public double PitchDegrees;
        public double BankDegrees;
    }

    /// <summary>One object of a group being placed: where it lies from the group's middle (metres east and north) and how it is turned.</summary>
    internal sealed class PlacementGroupItem
    {
        public string Asset;
        public double OffsetX;
        public double OffsetY;
        public double HeadingDegrees;
        public double PitchDegrees;
        public double BankDegrees;
        public double Height;
        public double? SourceGround;
    }

    /// <summary>A click while placing: the tile under the pointer (null outside the map) and the tile-local position.</summary>
    internal sealed class MapPlacement
    {
        public OmsiTileSummary Tile;
        public double LocalX;
        public double LocalY;

        /// <summary>Shift was held, so placing should continue with the same object.</summary>
        public bool KeepPlacing;

        /// <summary>The placement snapped, such as a junction onto a road; the position is where it snapped to.</summary>
        public bool Snapped;
    }

    /// <summary>
    /// A right-click in the map (ADR 098): what lies under the pointer, the object first, else the spline, else the tile, with the
    /// tile-local position and where on the screen the pointer was, in panel coordinates.
    /// </summary>
    internal sealed class MapContextHit
    {
        public OmsiTileSummary Tile;
        public OmsiObjectRecord Object;
        public OmsiSplineRecord Spline;

        /// <summary>A row of objects along a road under the pointer; not found by the map but by the shell, which knows the rows (M5).</summary>
        public KeyValuePair<OmsiTileSummary, OmsiSplineAttachmentRecord>? Row;
        public double LocalX;
        public double LocalY;
        public Vector2 ScreenPosition;
    }

    /// <summary>Where a placement snaps to: the object's origin in world metres, its heading and absolute height.</summary>
    internal sealed class PlacementSnap
    {
        public double WorldX;
        public double WorldY;
        public double HeadingDegrees;
        public double Height;
    }

    /// <summary>A connection point of a junction object to draw: where it is, which way a road leaves it and its state.</summary>
    internal struct JunctionMarker
    {
        public OmsiMapPoint Position;
        public float Height;
        public float HeadingDegrees;
        public OmsiJunctionPortState State;
        public bool IsSelected;
    }

    /// <summary>A handle of the selected spline: one of its ends, or its middle, which bends it.</summary>
    internal enum SplineHandleKind
    {
        Start,
        End,
        Curve
    }

    /// <summary>
    /// Continuous top-down view of a whole map in world metres. Pans and zooms, draws tiles, splines and objects that
    /// are visible, selects objects and, when editing is allowed, moves or rotates them by dragging, as the active
    /// <see cref="EditorTool"/> says. Ctrl+click and
    /// Ctrl+drag select several objects, which then move together. In placement mode a preview of the chosen object
    /// follows the pointer and a click reports where it should go.
    /// </summary>
    internal sealed partial class MapCanvasElement : VisualElement
    {
        private const float PickRadius = 8f;
        private const float HandleDistance = 30f;
        private const float HandleRadius = 6f;
        private const float DragThreshold = 4f;
        private const int QuadsPerMesh = 10000;

        // Colours of the vector layer come from the design tokens: EditorShell.uss maps them to the custom properties
        // --map-* on .map-canvas. The values here are the token colours, used until the stylesheet is resolved.
        private static readonly CustomStyleProperty<Color> TileProperty = new CustomStyleProperty<Color>("--map-tile");
        private static readonly CustomStyleProperty<Color> TileBorderProperty = new CustomStyleProperty<Color>("--map-tile-border");
        private static readonly CustomStyleProperty<Color> MissingTileProperty = new CustomStyleProperty<Color>("--map-tile-missing");
        private static readonly CustomStyleProperty<Color> SelectedTileProperty = new CustomStyleProperty<Color>("--map-tile-selected");
        private static readonly CustomStyleProperty<Color> SplineProperty = new CustomStyleProperty<Color>("--map-spline");
        private static readonly CustomStyleProperty<Color> ObjectProperty = new CustomStyleProperty<Color>("--map-object");
        private static readonly CustomStyleProperty<Color> TreeProperty = new CustomStyleProperty<Color>("--map-tree");
        private static readonly CustomStyleProperty<Color> SelectionProperty = new CustomStyleProperty<Color>("--map-selection");
        private static readonly CustomStyleProperty<Color> SelectionHaloProperty = new CustomStyleProperty<Color>("--map-selection-halo");
        private static readonly CustomStyleProperty<Color> ErrorProperty = new CustomStyleProperty<Color>("--map-error");
        private static readonly CustomStyleProperty<Color> WarningProperty = new CustomStyleProperty<Color>("--map-warning");
        private static readonly CustomStyleProperty<Color> PathRailProperty = new CustomStyleProperty<Color>("--map-path-rail");
        private static readonly CustomStyleProperty<Color> PlacementProperty = new CustomStyleProperty<Color>("--map-placement");
        private static readonly CustomStyleProperty<Color> HandleProperty = new CustomStyleProperty<Color>("--map-handle");
        private static readonly CustomStyleProperty<Color> WireProperty = new CustomStyleProperty<Color>("--map-wire");
        private static readonly CustomStyleProperty<Color> FenceProperty = new CustomStyleProperty<Color>("--map-fence");
        private static readonly CustomStyleProperty<Color> RouteProperty = new CustomStyleProperty<Color>("--map-route");
        private static readonly CustomStyleProperty<Color> QuietRouteProperty = new CustomStyleProperty<Color>("--map-route-quiet");

        private Color tileColor = Hex(0x202630);
        private Color missingTileColor = Mix(Hex(0x202630), Hex(0xEA7676), 0.3f);
        private Color tileBorderColor = Hex(0x414B59);
        private Color selectedTileColor = Hex(0xF08A32);
        private Color warningColor = Hex(0xE6B450);
        private Color errorColor = Hex(0xEA7676);
        private Color pathRailColor = Hex(0xB48EDB);
        private Color selectionHaloColor = Hex(0x171C23, 0.85f);
        private Color splineColor = Hex(0xF08A32, 0.95f);
        private Color quietSplineColor = Hex(0xF08A32, 0.5f);
        private Color32 objectColor = Hex(0x65A9D9, 0.95f);
        private Color headingColor = Hex(0x65A9D9, 0.55f);
        private Color selectedObjectColor = Hex(0xF2F4F7);
        private Color outlineFillColor = Hex(0x65A9D9, 0.3f);
        private Color outlineStrokeColor = Hex(0x65A9D9, 0.85f);
        private Color treeFillColor = Hex(0x55B887, 0.3f);
        private Color treeStrokeColor = Hex(0x55B887, 0.7f);
        private Color placementColor = Hex(0x55B887);
        private Color placementPointColor = Hex(0xF08A32);
        private Color placementFillColor = Hex(0x55B887, 0.25f);
        private Color boxFillColor = Hex(0xF2F4F7, 0.12f);
        private Color handleFillColor = Hex(0x29313D);
        private Color wireColor = Hex(0xAEB8C5, 0.9f);
        private Color fenceColor = Hex(0x7E8A99, 0.95f);
        private Color routeColor = Hex(0xF2F4F7);
        private Color quietRouteColor = Hex(0xAEB8C5, 0.55f);
        private Color stopOutlineColor = Hex(0x171C23);

        // Rotation rings in the 3D view, coloured like the X, Y and Z axes they turn about.
        private static readonly Color PitchRingColor = new Color(0.94f, 0.33f, 0.33f, 1f);
        private static readonly Color HeadingRingColor = new Color(0.42f, 0.85f, 0.42f, 1f);
        private static readonly Color BankRingColor = new Color(0.36f, 0.58f, 1f, 1f);
        private const float RingPickDistance = 7f;
        private const int RingSegments = 96;

        /// <summary>Rings stay at least this large on screen, so small objects can still be turned.</summary>
        private const float MinimumRingPixels = 60f;

        /// <summary>
        /// The angle a rotation ring changes. The rings form a gimbal in OMSI's order: heading turns about the vertical,
        /// pitch about the right axis after heading, bank about the forward axis after heading and pitch, so each ring
        /// changes exactly one stored angle.
        /// </summary>
        private enum RingAxis { None, Pitch, Heading, Bank }

        /// <summary>The direction an axis arrow of the move tool moves the selection: east, north or up.</summary>
        private enum MoveAxis { None, East, North, Up }

        /// <summary>Arrows are this long on screen; their heads this large.</summary>
        private const float ArrowPixels = 80f;
        private const float ArrowHeadPixels = 11f;

        /// <summary>Outlines are drawn from this scale on; further out the map shows markers only.</summary>
        private const float OutlineMetersPerPixel = 1.5f;

        /// <summary>
        /// An outline in the object frame with its extent, for culling and picking. Outer contours run
        /// counter-clockwise and holes clockwise, so a non-zero fill leaves the holes open.
        /// </summary>
        internal sealed class Footprint
        {
            public Vector2[][] Contours;
            public float Radius;
            public float Area;
            public bool IsTree;

            /// <summary>True when the textured view draws a model of this kind, so marker and outline can stay away.</summary>
            public bool HasModel;

            /// <summary>The convex hull, drawn instead of the contours when the object is only a few pixels large.</summary>
            public Vector2[] Hull;
            public Vector2[][] HullContours;
        }

        /// <summary>Objects only this many pixels across are outlined by their hull; their contours would not show.</summary>
        private const float HullPixels = 12f;

        /// <summary>
        /// The objects of a tile with their outlines looked up once, and the map area they cover with their outlines, so
        /// a redraw skips tiles out of view instead of testing every object. Built again after edits and new outlines.
        /// </summary>
        private sealed class TileObjects
        {
            public OmsiTileSummary Tile;
            public Rect Bounds;
            public OmsiObjectRecord[] Records;

            /// <summary>The outline of each record, or null when it has none.</summary>
            public Footprint[] Footprints;
            public OmsiObjectRecord[] ModelLess;
        }

        private readonly Dictionary<(int X, int Y), TileObjects> objectsByTile = new Dictionary<(int, int), TileObjects>();
        private readonly Dictionary<(int X, int Y), OmsiTileSummary> tileByPosition = new Dictionary<(int, int), OmsiTileSummary>();
        private readonly Dictionary<string, HashSet<OmsiTileSummary>> objectTilesByAsset = new Dictionary<string, HashSet<OmsiTileSummary>>(StringComparer.OrdinalIgnoreCase);
        private OmsiTileSummary borderTile;
        private int borderGroundVersion;
        private readonly List<Vector3> borderPoints = new List<Vector3>();
        private bool objectsByTileOutdated = true;

        private readonly Dictionary<string, Footprint> footprints = new Dictionary<string, Footprint>(StringComparer.OrdinalIgnoreCase);

        private enum DragMode { None, Pan, MovePending, Move, Rotate, Box, Orbit, OrbitPan, Turn, SplineEnd, JunctionArm, MarkingPoint }

        /// <summary>How an anchor of the markings tool is drawn: a ring, or a diamond for a free marking point, filled where it snapped and hollow where it was set freely.</summary>
        public enum MarkingAnchorKind : byte
        {
            Anchor,
            SnappedPoint,
            FreePoint
        }

        private sealed class SplinePath
        {
            public OmsiTileSummary Tile;
            public OmsiSplineRecord Record;
            public string AssetPath;

            /// <summary>Heights at both ends, for markers in the 3D view.</summary>
            public float StartHeight;
            public float EndHeight;

            /// <summary>The centre line's height at each of <see cref="Points"/>, along the spline's height curve.</summary>
            public float[] Heights;
            public Vector2[] Points;
            public OmsiMapPoint TrafficLabelPoint;
            public Rect Bounds;

            /// <summary>Overhead lines and fences are drawn as thin lines instead of road lines.</summary>
            public OmsiSplineLineKind LineKind;

            /// <summary>What the 3D pick takes the spline for; built on demand, null without a surface.</summary>
            public OmsiSplineRibbon Ribbon;

            public bool RibbonBuilt;
            public bool HasRules;
            public int QueryVersion;
            public (int X, int Y)[] Buckets;
        }

        private IReadOnlyDictionary<string, OmsiSplineLineKind> splineLineKinds = new Dictionary<string, OmsiSplineLineKind>();

        private IEnumerable<SplinePath> splines => splineByRecord.Values;
        private sealed class SplineBucket
        {
            public readonly List<SplinePath> Paths = new List<SplinePath>();
            public readonly List<SplinePath> Rules = new List<SplinePath>();
            public float MinimumHeight = float.MaxValue;
            public float MaximumHeight = float.MinValue;
        }

        private sealed class SplineInput
        {
            public OmsiTileSummary Tile;
            public OmsiTileSummary TileSnapshot;
            public OmsiSplineRecord Record;
            public OmsiSplineRecord Snapshot;
            public bool HasRules;
        }

        private readonly Dictionary<(int X, int Y), SplineBucket> splineBuckets = new Dictionary<(int, int), SplineBucket>();
        private readonly Dictionary<(int X, int Y), List<SplinePath>> splinesByTile = new Dictionary<(int, int), List<SplinePath>>();
        private Task<List<SplinePath>> splineCacheTask;
        private IVisualElementScheduledItem splineCachePoll;
        private readonly Dictionary<(int X, int Y), OmsiTileSummary> pendingSplineTiles = new Dictionary<(int, int), OmsiTileSummary>();
        private int splineGeneration;
        private int splineQueryVersion;
        private readonly Dictionary<string, Vector3?> splineExtents = new Dictionary<string, Vector3?>(StringComparer.Ordinal);
        private float maximumSplineReach;
        private static readonly MethodInfo CloneRecordMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        private static T SnapshotCanvasRecord<T>(T record) where T : class
        {
            return (T)CloneRecordMethod.Invoke(record, null);
        }

        /// <summary>The path of each spline record, found by reference: a selection of thousands must not search the list for each.</summary>
        private readonly Dictionary<OmsiSplineRecord, SplinePath> splineByRecord = new Dictionary<OmsiSplineRecord, SplinePath>();

        /// <summary>A lane that timetable lines drive, once however many lines share it.</summary>
        private sealed class RouteLane
        {
            public Vector2[] Points;
            public Rect Bounds;
            public HashSet<int> Lines;
        }

        private sealed class RouteStop
        {
            public Vector2 Position;
            public string Name;
            public int ObjectId;
        }

        private readonly List<RouteLane> routeLanes = new List<RouteLane>();
        private readonly List<RouteStop> routeStops = new List<RouteStop>();
        private readonly List<HashSet<int>> routeLineStops = new List<HashSet<int>>();
        private readonly List<string> routeLineNames = new List<string>();
        private int highlightedLine = -1;
        private bool showRoutes;

        /// <summary>Stop names are written from this scale on, or further out for the stops of the highlighted line.</summary>
        private const float StopLabelMetersPerPixel = 1.2f;

        // Road drawing: the canvas reports the pointer and clicks in world metres; the shell plans the road and hands back
        // what to draw. Previews are only drawn, never part of the map until the shell builds them.
        private bool roadMode;
        private readonly List<Vector2[]> roadPreview = new List<Vector2[]>();

        // Heights of the preview points, for the 3D view; null where none were given.
        private readonly List<float[]> roadPreviewHeights = new List<float[]>();
        private readonly List<Vector2[]> roadAccent = new List<Vector2[]>();
        private bool roadPreviewValid;
        private readonly List<KeyValuePair<Vector2, OmsiRoadIssueSeverity>> roadIssues = new List<KeyValuePair<Vector2, OmsiRoadIssueSeverity>>();
        private Vector2? roadSnap;

        // Dashed construction lines of the road tool, such as the legs to a curve's control point; in map coordinates.
        private readonly List<Vector2[]> roadGuides = new List<Vector2[]>();
        private readonly List<float[]> roadGuideHeights = new List<float[]>();
        private bool roadGuideDots = true;

        // The anchors of the markings tool (ADR 044) in map coordinates with their heights, the one under the pointer and
        // the one a line starts from; -1 for none.
        private readonly List<Vector3> markingAnchors = new List<Vector3>();
        private readonly List<MarkingAnchorKind> markingAnchorKinds = new List<MarkingAnchorKind>();
        private Vector2? markingSnapTarget;
        private Vector2 markingSnapDirection;
        private bool markingDragMoved;
        private int hoveredAnchor = -1;
        private int pickedAnchor = -1;

        private readonly List<JunctionMarker> junctionMarkers = new List<JunctionMarker>();
        private Vector2? roadStart;
        private Vector2? roadCursor;
        private float? roadCursorHeight;
        private OmsiSplineRecord selectedSpline;

        /// <summary>World positions of the arm handles of the selected junction, or none.</summary>
        private readonly List<OmsiMapPoint> armHandles = new List<OmsiMapPoint>();
        private int armDiamondsFrom = int.MaxValue;

        /// <summary>Free spline ends are drawn while building roads from this scale on.</summary>
        private const float FreeEndMetersPerPixel = 2f;
        private const float HighlightedStopLabelMetersPerPixel = 6f;

        /// <summary>Average width of a character of a stop name at 12 px, for keeping names apart.</summary>
        private const float LabelCharacterPixels = 6.6f;

        /// <summary>Stops with the same name closer than this on screen get one name.</summary>
        private const float SameNamePixels = 80f;
        private OmsiMapSummary summary;
        private double tileSize = 300.0;
        private double originX;
        private double originY;
        private Rect mapBounds;

        // View: map-relative metres at the centre of the element and metres per pixel.
        private Vector2 center;
        private float metersPerPixel = 1f;
        private bool hasView;
        private int visibilityRadiusTiles = TileVisibilitySettings.DefaultRadiusTiles;
        private bool visibilityLimitTopDown;

        // True until the user pans or zooms; a fitted view refits when the element changes size.
        private bool isFitted;
        private float slowestDrawMilliseconds;

        // Kept between redraws, so drawing markers allocates nothing while the view pans.
        private readonly List<Vector2> markerCenters = new List<Vector2>();
        private bool[] occupiedCells = new bool[0];

        private OmsiTileSummary selectedTile;

        // The selection; the primary object is the last one, the one the inspector and a single rotation handle show.
        private OmsiObjectRecord selectedObject;
        private readonly List<MapSelectionItem> selection = new List<MapSelectionItem>();
        private readonly HashSet<OmsiObjectRecord> selectedRecords = new HashSet<OmsiObjectRecord>();

        // A click on a member of a larger selection keeps the group for dragging; without a drag it selects only it.
        private MapSelectionItem clickedMember;

        private DragMode dragMode;
        private int dragPointerId = -1;
        private Vector2 dragStartPointer;

        /// <summary>True while the selection box in progress was started with Shift: it takes only splines, even over objects.</summary>
        private bool boxSplinesOnly;

        // A right button press that may end as a right-click: it opens the context menu if the pointer barely moves until release.
        private bool rightClickCandidate;
        private Vector2 rightDownPosition;
        private const float RightClickSlack = 4f;
        private Vector2 dragLastPointer;
        private double dragStartLocalX;
        private double dragStartLocalY;
        private double previewLocalX;
        private double previewLocalY;
        private double previewHeading;
        private double previewPitch;
        private double previewBank;

        // Several selected objects turn together: their positions swing clockwise around the middle of the selection
        // and every heading changes by the same angle. The pivot is in map metres and kept in double, so a turn far
        // from the map origin saves to the millimetre.
        private double groupPivotX;
        private double groupPivotY;
        private double groupTurn;

        // 3D view: a move slides over the horizontal plane through the grabbed point; a turn follows the pointer
        // around the ring's centre, adding up the angle step by step so it may go round more than once.
        private Vector3 moveGrabPoint;
        private RingAxis hoveredRing;
        private RingAxis activeRing;
        private Vector3 turnCentre;
        private Vector3 turnAxis;
        private Vector3 turnLastVector;
        private double turnStartAngle;
        private double turnAngle;
        private readonly Label angleLabel;

        // Move tool: the arrow under the pointer and the one being dragged. A drag along an arrow keeps the offset
        // along its axis, in metres from where the drag started; the height offset applies to the whole selection.
        private MoveAxis hoveredArrow;
        private MoveAxis activeArrow;
        private Vector3 arrowOrigin;
        private float arrowStartParameter;
        private double previewHeightOffset;

        // Placement mode: the object to place and the map position under the pointer, if any.
        private string placementAsset;
        private List<PlacementGroupItem> placementGroup;
        private double placementHeading;
        private PlacementSnap placementSnap;
        private Vector2? placementPointer;

        public MapCanvasElement()
        {
            AddToClassList("map-canvas");
            focusable = true;
            pickingMode = PickingMode.Position;
            generateVisualContent += Draw;
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerLeaveEvent>(_ =>
            {
                hoverPosition = null;
                if (ReportGroundPointer)
                    GroundPointerMoved?.Invoke(null);
            });
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerCaptureOutEvent>(_ => CancelDrag());
            RegisterCallback<PointerLeaveEvent>(_ =>
            {
                SetPlacementPointer(null);
                ClearHoveredAdder();
                if (pointerBadge != null)
                    pointerBadge.style.display = DisplayStyle.None;
            });
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<KeyDownEvent>(OnKeyDown);
            RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            RegisterCallback<CustomStyleResolvedEvent>(OnCustomStyleResolved);

            angleLabel = new Label { pickingMode = PickingMode.Ignore };
            angleLabel.AddToClassList("map-angle-label");
            angleLabel.style.display = DisplayStyle.None;
            Add(angleLabel);

            roadPreviewOverlay = new VisualElement { pickingMode = PickingMode.Ignore };
            roadPreviewOverlay.style.position = Position.Absolute;
            roadPreviewOverlay.style.left = 0f;
            roadPreviewOverlay.style.top = 0f;
            roadPreviewOverlay.style.right = 0f;
            roadPreviewOverlay.style.bottom = 0f;
            roadPreviewOverlay.generateVisualContent += DrawRoadPreviewOverlay;
            Add(roadPreviewOverlay);
        }

        // Dedicated overlay for pointer-driven tool previews (terrain brush ring, road/marking previews) so pointer
        // movement repaints only the preview geometry instead of the entire map vector layer.
        private readonly VisualElement roadPreviewOverlay;

        private bool HasRoadPreviewContent => roadPreview.Count > 0 || roadAccent.Count > 0 || roadGuides.Count > 0 ||
                                              markingAnchors.Count > 0 || roadIssues.Count > 0 || roadSnap.HasValue || roadStart.HasValue ||
                                              roadCursor.HasValue;

        // A tool icon that follows the pointer, for modes where a click acts on what is under it (a paint bucket for covering a tile).
        // The round badge holds the icon as a child that fills its padded content, so the icon sits in the middle of the circle.
        private VisualElement pointerBadge;
        private IconElement pointerBadgeImage;
        private string pointerBadgeIcon;

        /// <summary>Shows the named icon beside the pointer while it is over the map, or none with null.</summary>
        public void SetPointerBadge(string icon)
        {
            pointerBadgeIcon = icon;
            if (icon == null)
            {
                if (pointerBadge != null)
                    pointerBadge.style.display = DisplayStyle.None;
                return;
            }
            if (pointerBadge == null)
            {
                pointerBadge = new VisualElement();
                pointerBadge.AddToClassList("map-pointer-badge");
                pointerBadge.pickingMode = PickingMode.Ignore;
                pointerBadge.style.display = DisplayStyle.None;
                pointerBadgeImage = new IconElement(icon);
                pointerBadgeImage.pickingMode = PickingMode.Ignore;
                pointerBadge.Add(pointerBadgeImage);
                Add(pointerBadge);
            }
            else
                pointerBadgeImage.SetIcon(icon);
        }

        /// <summary>Puts the badge at a world point instead of where the pointer is; for command-line checks, which have no pointer.</summary>
        public void PlacePointerBadgeAtWorld(OmsiMapPoint point)
        {
            if (pointerBadge != null && pointerBadgeIcon != null)
                MovePointerBadge(MapToScreen(WorldToMap(point)));
        }

        private void MovePointerBadge(Vector2 local)
        {
            pointerBadge.style.left = local.x + 12f;
            pointerBadge.style.top = local.y + 10f;
            pointerBadge.style.display = DisplayStyle.Flex;
        }

        private void OnCustomStyleResolved(CustomStyleResolvedEvent evt)
        {
            var style = evt.customStyle;
            if (style.TryGetValue(TileProperty, out var tile))
                tileColor = tile;
            if (style.TryGetValue(TileBorderProperty, out var border))
                tileBorderColor = border;
            if (style.TryGetValue(MissingTileProperty, out var missing))
                missingTileColor = Mix(tileColor, missing, 0.3f);
            if (style.TryGetValue(SelectedTileProperty, out var selectedTile))
                selectedTileColor = selectedTile;
            if (style.TryGetValue(SplineProperty, out var spline))
            {
                splineColor = WithAlpha(spline, 0.95f);
                quietSplineColor = WithAlpha(spline, 0.5f);
            }
            if (style.TryGetValue(ObjectProperty, out var objectColorValue))
            {
                objectColor = WithAlpha(objectColorValue, 0.95f);
                headingColor = WithAlpha(objectColorValue, 0.55f);
                outlineFillColor = WithAlpha(objectColorValue, 0.3f);
                outlineStrokeColor = WithAlpha(objectColorValue, 0.85f);
            }
            if (style.TryGetValue(TreeProperty, out var tree))
            {
                treeFillColor = WithAlpha(tree, 0.3f);
                treeStrokeColor = WithAlpha(tree, 0.7f);
            }
            if (style.TryGetValue(SelectionProperty, out var selected))
            {
                selectedObjectColor = selected;
                boxFillColor = WithAlpha(selected, 0.12f);
            }
            if (style.TryGetValue(SelectionHaloProperty, out var halo))
                selectionHaloColor = WithAlpha(halo, 0.85f);
            if (style.TryGetValue(ErrorProperty, out var error))
                errorColor = error;
            if (style.TryGetValue(WarningProperty, out var warning))
                warningColor = warning;
            if (style.TryGetValue(PathRailProperty, out var rail))
                pathRailColor = rail;
            if (style.TryGetValue(PlacementProperty, out var placement))
            {
                placementColor = placement;
                placementFillColor = WithAlpha(placement, 0.25f);
            }
            if (style.TryGetValue(HandleProperty, out var handle))
                handleFillColor = handle;
            if (style.TryGetValue(WireProperty, out var wire))
                wireColor = WithAlpha(wire, 0.9f);
            if (style.TryGetValue(FenceProperty, out var fence))
                fenceColor = WithAlpha(fence, 0.95f);
            if (style.TryGetValue(RouteProperty, out var route))
                routeColor = route;
            if (style.TryGetValue(QuietRouteProperty, out var quietRoute))
                quietRouteColor = WithAlpha(quietRoute, 0.55f);
            if (style.TryGetValue(TileProperty, out var outline))
                stopOutlineColor = outline;
            MarkDirtyRepaint();
        }

        private static Color Hex(int rgb, float alpha = 1f)
        {
            return new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }

        private static Color Mix(Color from, Color to, float amount)
        {
            var mixed = Color.Lerp(from, to, amount);
            mixed.a = 1f;
            return mixed;
        }

        /// <summary>An object was clicked; the tile and record identify it.</summary>
        public event Action<OmsiTileSummary, OmsiObjectRecord> ObjectSelected;

        /// <summary>An object was Ctrl+clicked to add it to the selection or take it out.</summary>
        public event Action<OmsiTileSummary, OmsiObjectRecord> ObjectToggled;

        /// <summary>A box was dragged with Ctrl; the objects inside it, to add to the selection.</summary>
        public event Action<List<MapSelectionItem>> ObjectsBoxSelected;

        /// <summary>A box was dragged with Ctrl that holds no object but touches splines; they are to be added to the selection.</summary>
        public event Action<List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>> SplinesBoxSelected;

        /// <summary>Empty space inside a tile was clicked.</summary>
        public event Action<OmsiTileSummary> TileClicked;

        /// <summary>A spline was clicked where no object is.</summary>
        public event Action<OmsiTileSummary, OmsiSplineRecord> SplineClicked;

        /// <summary>The right button was pressed and released without dragging: the shell shows a context menu for what is there.</summary>
        public event Action<MapContextHit> ContextRequested;

        /// <summary>While building roads: the pointer moved to a world position, east and north in metres.</summary>
        public event Action<double, double> RoadPointerMoved;

        /// <summary>While building roads: a left click at a world position.</summary>
        public event Action<double, double> RoadClicked;

        /// <summary>While building roads: raised just before <see cref="RoadClicked"/> with whether Shift was held.</summary>
        public event Action<double, double, bool> RoadClickedWithShift;

        /// <summary>A marking point is pressed in the plan view; the index is its place among the anchors given to <see cref="SetMarkingAnchors"/>.</summary>
        public event Action<int> MarkingPointDragStarted;

        /// <summary>The pressed marking point was dragged past the click threshold to a world position; true while Shift is held.</summary>
        public event Action<double, double, bool> MarkingPointDragged;

        /// <summary>The dragged marking point was let go at a world position; true while Shift is held.</summary>
        public event Action<double, double, bool> MarkingPointDropped;

        /// <summary>Dragging a marking point was cancelled, or the press ended as a click; nothing is moved.</summary>
        public event Action MarkingPointDragCancelled;

        /// <summary>True while Shift was held at the last pointer move over the map.</summary>
        public bool PointerShift { get; private set; }

        /// <summary>Takes a Shift pressed or released without the pointer moving, so what depends on it can be shown at once.</summary>
        public void SetPointerShift(bool held)
        {
            PointerShift = held;
        }

        /// <summary>While building roads: the left button was let go, as when a brush stroke ends.</summary>
        public event Action RoadReleased;

        /// <summary>A handle of the selected spline is being dragged.</summary>
        public event Action<SplineHandleKind> SplineEndDragStarted;

        /// <summary>The dragged spline handle is at a world position; true while Alt is held.</summary>
        public event Action<double, double, bool> SplineEndDragged;

        /// <summary>The dragged spline handle was let go at a world position; true while Alt is held.</summary>
        public event Action<double, double, bool> SplineEndDropped;

        /// <summary>Dragging a spline handle was cancelled; nothing changes.</summary>
        public event Action SplineEndDragCancelled;

        /// <summary>An arm handle of the selected junction is being dragged, by the arm's place among its handles.</summary>
        public event Action<int> ArmDragStarted;

        /// <summary>The dragged arm handle is at a world position; true while Alt is held.</summary>
        public event Action<double, double, bool> ArmDragged;

        /// <summary>The dragged arm handle was let go at a world position; true while Alt is held.</summary>
        public event Action<double, double, bool> ArmDropped;

        /// <summary>Dragging an arm handle was cancelled; nothing changes.</summary>
        public event Action ArmDragCancelled;

        /// <summary>True while an arm handle is held by the pointer (not for drags started without one, e.g. by a command-line argument); set before <see cref="ArmDragStarted"/>.</summary>
        public bool ArmGrabbed { get; private set; }

        /// <summary>Where the pointer pressed the arm handle, in world east and north; valid while <see cref="ArmGrabbed"/> and at <see cref="ArmDropped"/>.</summary>
        public (double X, double Y) ArmGrabPoint { get; private set; }

        /// <summary>True once the pointer has left the press point by the drag threshold since the arm handle was grabbed; a release before that is a click.</summary>
        public bool ArmDragMoved { get; private set; }

        /// <summary>The selection was moved, or its object rotated, by dragging and the pointer was released.</summary>
        public event Action<List<MapObjectEdit>> ObjectsEdited;

        /// <summary>The selection is being dragged by this many metres east and north; the edit follows on release.</summary>
        public event Action<IReadOnlyList<MapSelectionItem>, double, double, double> MovePreviewed;

        /// <summary>The selected object is being turned to this heading; the edit follows on release.</summary>
        public event Action<OmsiTileSummary, OmsiObjectRecord, double> HeadingPreviewed;

        /// <summary>The selected object is being turned on a ring in the 3D view; heading, pitch and bank follow.</summary>
        public event Action<OmsiTileSummary, OmsiObjectRecord, double, double, double> OrientationPreviewed;

        /// <summary>Several selected objects are being turned together; their poses as they would be saved, the edit follows on release.</summary>
        public event Action<List<MapObjectEdit>> GroupTurnPreviewed;

        /// <summary>A move or turn ended, whether it was released or cancelled.</summary>
        public event Action PreviewEnded;

        /// <summary>The map was left-clicked in placement mode.</summary>
        public event Action<MapPlacement> PlacementRequested;

        /// <summary>
        /// The placement preview changed: the object, its map position under the pointer and its heading; a null
        /// position when the pointer is off the map or placement ended.
        /// </summary>
        public event Action<string, Vector2?, double, double?> PlacementPreviewed;

        /// <summary>
        /// Where each object of a group being placed would stand (map-relative metres) with the group's turn, whenever the pointer or the
        /// turn changes; null when no group is being placed.
        /// </summary>
        internal event Action<List<PlacementGroupItem>, List<Vector2>, double> GroupPlacementPreviewed;

        /// <summary>
        /// Asked with the world position under the pointer while placing; returns where the object snaps to, such as a
        /// junction onto a road, or null to place it freely. Alt places freely.
        /// </summary>
        public Func<double, double, PlacementSnap> PlacementSnapper { get; set; }

        /// <summary>The view changed its scale, centre or 3D camera, so labels showing the scale can follow.</summary>
        public event Action ViewChanged;

        private int notifiedViewStamp;
        private bool viewCheckScheduled;

        /// <summary>
        /// The one place that raises <see cref="ViewChanged"/>: every view change, whichever way it came (wheel, pan, buttons, command line,
        /// 3D camera), repaints the element, and the draw compares the camera with the one last announced. The announcement is
        /// deferred out of the draw, so listeners may change other elements.
        /// </summary>
        private void CheckViewChanged()
        {
            if (viewCheckScheduled || summary == null || !hasView || CameraStamp == notifiedViewStamp)
                return;
            viewCheckScheduled = true;
            schedule.Execute(() =>
            {
                viewCheckScheduled = false;
                var stamp = CameraStamp;
                if (summary == null || stamp == notifiedViewStamp)
                    return;
                notifiedViewStamp = stamp;
                ViewChanged?.Invoke();
            });
        }

        /// <summary>When false, objects can be selected but not dragged.</summary>
        public bool AllowEditing { get; set; }

        /// <summary>When false, splines and junction arms show no handles, as while a chrono variant is edited.</summary>
        public bool AllowSplineEditing { get; set; } = true;

        /// <summary>When false, the road mode shows no circles at free spline ends, as the markings tool needs none.</summary>
        public bool ShowSplineEnds { get; set; } = true;

        /// <summary>
        /// The active tool: dragging an object moves the selection freely with <see cref="EditorTool.Drag"/> and
        /// <see cref="EditorTool.Move"/>, which also shows axis arrows; the rotation handle and rings appear only with
        /// <see cref="EditorTool.Rotate"/>. Selecting works with every tool.
        /// </summary>
        public EditorTool Tool
        {
            get => tool;
            set
            {
                if (tool == value)
                    return;
                CancelDrag();
                tool = value;
                hoveredRing = RingAxis.None;
                hoveredArrow = MoveAxis.None;
                MarkDirtyRepaint();
            }
        }

        private EditorTool tool;

        /// <summary>
        /// When true, the east and north arrows of the move tool follow the heading of the selected object instead of
        /// the tile axes, so an object turned off the grid can slide along and across its own direction.
        /// </summary>
        public bool LocalArrowAxes
        {
            get => localArrowAxes;
            set
            {
                if (localArrowAxes == value)
                    return;
                localArrowAxes = value;
                MarkDirtyRepaint();
            }
        }

        private bool localArrowAxes;
        private double arrowHeadingDegrees;

        private bool CanMove => AllowEditing && (tool == EditorTool.Drag || tool == EditorTool.Move);

        private bool HasArrows => AllowEditing && tool == EditorTool.Move && selection.Count > 0 && selectedObject != null;

        private bool CanRotate => AllowEditing && tool == EditorTool.Rotate;

        public float MetersPerPixel => metersPerPixel;

        /// <summary>How long the last redraw from above took, and how many there were; read by the benchmark run.</summary>
        public float LastDrawMilliseconds { get; private set; }

        public int DrawCount { get; private set; }

        /// <summary>
        /// True in the 3D view: the right button turns the camera in place when <see cref="FreeLookCamera"/> is true,
        /// otherwise around <see cref="OrbitTarget"/>; the middle button moves it. The left button does what it does from above:
        /// it selects objects by their models or markers,
        /// Ctrl+click and Ctrl+drag select several, dragging moves them over the ground, rings turn a single object, and
        /// in placement mode a click places on the ground. Zoom, fitting and centring move the camera. The element draws
        /// the selected tile, markers, selection, rings, placement preview and selection box over the scene.
        /// </summary>
        public bool ThreeDimensional { get; private set; }

        /// <summary>Right-button dragging turns the camera in place when true, or around its target when false.</summary>
        public bool FreeLookCamera { get; set; } = true;

        /// <summary>The object models of the 3D view, for picking objects and placing the rings; null leaves 3D editing off.</summary>
        public MapObjectRenderer ObjectRenderer { get; set; }

        /// <summary>Ground height at a map position, for the point the 3D camera looks at.</summary>
        public Func<Vector2, float> GroundHeight { get; set; }

        /// <summary>
        /// How far the cross-section of a spline type reaches, for pointing at splines in 3D: x the left edge (negative), y the right edge,
        /// z how high its surface lies above the spline; null for a type that has no surface. Null leaves splines out of 3D picking.
        /// </summary>
        public Func<string, Vector3?> SplineExtent
        {
            get => splineExtent;
            set
            {
                splineExtent = value;
                splineExtents.Clear();
                maximumSplineReach = 0f;
                foreach (var path in splines)
                {
                    path.RibbonBuilt = false;
                    CacheSplineExtent(path.AssetPath ?? string.Empty);
                }
            }
        }

        private Func<string, Vector3?> splineExtent;

        private readonly List<OmsiSplineRibbon> visibleSplineRibbons = new List<OmsiSplineRibbon>();

        /// <summary>Changes whenever the heights <see cref="GroundHeight"/> gives change, so heights kept for drawing are taken anew.</summary>
        public Func<int> GroundVersion { get; set; }

        /// <summary>The point the 3D camera looks at, in map-relative metres.</summary>
        public Vector2 OrbitTarget { get; private set; }

        public float OrbitHeight { get; private set; }

        /// <summary>Heading of the 3D camera in degrees, clockwise from north.</summary>
        public float OrbitYaw { get; private set; }

        /// <summary>Tilt of the 3D camera below the horizon in degrees.</summary>
        public float OrbitPitch { get; private set; } = 40f;

        public float OrbitDistance { get; private set; } = 300f;

        /// <summary>Switches to the 3D view, looking at the centre of the map view from a distance that shows about as much.</summary>
        public void EnterOrbitView()
        {
            CancelDrag();
            ThreeDimensional = true;
            OrbitTarget = center;
            OrbitHeight = GroundHeight != null ? GroundHeight(OrbitTarget) : 0f;
            OrbitDistance = Mathf.Clamp(layout.height * metersPerPixel, 20f, 15000f);
            OrbitPitch = 40f;
            OrbitYaw = 0f;
            MarkDirtyRepaint();
        }

        /// <summary>Sets the 3D camera directly, for example from the command line.</summary>
        public void SetOrbit(float yawDegrees, float pitchDegrees, float distance)
        {
            OrbitYaw = (yawDegrees % 360f + 360f) % 360f;
            OrbitPitch = Mathf.Clamp(pitchDegrees, -89f, 89f);
            OrbitDistance = Mathf.Clamp(distance, 5f, 15000f);
            MarkDirtyRepaint();
        }

        public void LookOrbitInPlace(float yawDegrees, float pitchDegrees)
        {
            var oldRotation = Quaternion.Euler(OrbitPitch, OrbitYaw, 0f);
            var cameraPosition = new Vector3(OrbitTarget.x, OrbitHeight, OrbitTarget.y) - oldRotation * Vector3.forward * OrbitDistance;
            OrbitYaw = (yawDegrees % 360f + 360f) % 360f;
            OrbitPitch = Mathf.Clamp(pitchDegrees, -89f, 89f);
            var newRotation = Quaternion.Euler(OrbitPitch, OrbitYaw, 0f);
            var newTarget = cameraPosition + newRotation * Vector3.forward * OrbitDistance;
            OrbitTarget = new Vector2(newTarget.x, newTarget.z);
            OrbitHeight = newTarget.y;
            MarkDirtyRepaint();
        }

        public void MoveOrbitTarget(Vector3 delta)
        {
            OrbitTarget += new Vector2(delta.x, delta.z);
            OrbitHeight += delta.y;
            MarkDirtyRepaint();
        }

        /// <summary>Returns to the map from above, centred where the 3D camera looked.</summary>
        public void LeaveOrbitView()
        {
            CancelDrag();
            ThreeDimensional = false;
            center = OrbitTarget;
            hasView = true;
            isFitted = false;
            MarkDirtyRepaint();
        }

        /// <summary>
        /// Pixels at the left, top, right and bottom edge that floating panels cover; fitting the map leaves them out.
        /// </summary>
        public Vector4 FitInsets
        {
            get => fitInsets;
            set
            {
                if (value == fitInsets)
                    return;
                fitInsets = value;
                // A fitted map follows panels that open, close or get their size after the map was fitted.
                if (isFitted && hasView && !ThreeDimensional)
                    FitToMap();
            }
        }

        private Vector4 fitInsets;

        /// <summary>Map-relative metres at the centre of the view; world metres minus <see cref="OriginX"/> and <see cref="OriginY"/>.</summary>
        public Vector2 Center => center;

        /// <summary>World metres of the map's lowest tile corner, which the view draws relative to.</summary>
        public double OriginX => originX;

        public double OriginY => originY;

        public bool HasView => hasView && summary != null;

        /// <summary>
        /// True while ground, splines and objects are drawn textured below the view. The view then leaves tiles unfilled,
        /// draws spline lines thin and faint, and leaves out marker and outline of objects that show a model; objects
        /// without a model keep them, and the selection is drawn as always.
        /// </summary>
        public bool TexturedView { get; set; }

        /// <summary>
        /// True while the contour lines of the topology view are on screen: the view then leaves the tiles unfilled also
        /// without textures, so the lines, which the ground camera draws below the view, show on the dark background.
        /// </summary>
        public bool ContourLinesBelow { get; set; }

        /// <summary>
        /// When on, <see cref="GroundPointerMoved"/> reports where the pointer is on the ground (all tools, 2D and 3D). Off by
        /// default so the pointer costs nothing while no view needs it.
        /// </summary>
        public bool ReportGroundPointer { get; set; }

        /// <summary>The pointer is at a map-relative ground position, or null once it left the view or points past the ground (3D).</summary>
        public event Action<Vector2?> GroundPointerMoved;

        /// <summary>Tells whether the textured view draws a model for an object file; null when no models are known.</summary>
        public Func<string, bool> HasModel
        {
            get => hasModel;
            set
            {
                hasModel = value;
                UpdateModelFlags();
            }
        }

        private Func<string, bool> hasModel;

        /// <summary>Takes newly loaded models into account.</summary>
        public void UpdateModelFlags()
        {
            foreach (var pair in footprints)
                pair.Value.HasModel = hasModel != null && hasModel(pair.Key);
            if (!objectsByTileOutdated)
            {
                var availability = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach (var group in objectsByTile.Values)
                {
                    var modelLess = new List<OmsiObjectRecord>();
                    foreach (var item in group.Records)
                    {
                        var asset = item.AssetPath ?? string.Empty;
                        if (!availability.TryGetValue(asset, out var modeled))
                            availability[asset] = modeled = hasModel != null && hasModel(asset);
                        if (!modeled)
                            modelLess.Add(item);
                    }
                    group.ModelLess = modelLess.ToArray();
                }
            }
            MarkDirtyRepaint();
        }

        public bool IsPlacing => placementAsset != null;

        /// <summary>The pointer is held down and has begun to move something (not a mere press on an object): an object, a handle, the view (pan, orbit) or a selection box. The inspector dims while it is.</summary>
        public bool IsMovingWithPointer
        {
            get
            {
                if (dragMode == DragMode.None || dragMode == DragMode.MovePending)
                    return false;
                // A camera drag counts once the pointer has really moved (latched, so it cannot switch back and forth); a mere right or middle press does not.
                if (dragMode == DragMode.Pan || dragMode == DragMode.Orbit || dragMode == DragMode.OrbitPan)
                    return cameraDragMoved;
                return true;
            }
        }

        private bool cameraDragMoved;

        /// <summary>The camera as one value (2D centre and zoom, 3D target, angles and distance); it changes whenever the view moves, however it was moved.</summary>
        public int CameraStamp => HashCode.Combine(center.x, center.y, metersPerPixel, OrbitTarget.x, OrbitTarget.y, OrbitHeight, OrbitYaw, HashCode.Combine(OrbitPitch, OrbitDistance));

        /// <summary>Several objects are being placed together, as pasted from the clipboard; the pointer holds their middle.</summary>
        public bool IsPlacingGroup => placementGroup != null;

        /// <summary>Heading of the placement preview in degrees.</summary>
        public double PlacementHeading
        {
            get => placementHeading;
            set
            {
                placementHeading = (value % 360.0 + 360.0) % 360.0;
                NotifyPlacementPreview();
                MarkDirtyRepaint();
            }
        }

        private void NotifyPlacementPreview()
        {
            // A group has its own preview: each object in its model.
            PlacementPreviewed?.Invoke(placementGroup != null ? null : placementAsset, placementAsset != null && placementGroup == null ? PlacementPosition : null,
                PlacementPreviewHeading, placementSnap?.Height);
            if (GroupPlacementPreviewed == null)
                return;
            if (placementGroup != null && PlacementPosition.HasValue)
            {
                var items = new List<PlacementGroupItem>(placementGroup.Count);
                var positions = new List<Vector2>(placementGroup.Count);
                foreach (var pair in GroupPositions(PlacementPosition.Value, out var turn))
                {
                    items.Add(pair.Key);
                    positions.Add(pair.Value);
                }
                GroupPlacementPreviewed(items, positions, placementHeading);
            }
            else
                GroupPlacementPreviewed(null, null, 0.0);
        }

        /// <summary>Where the placement preview stands: snapped, or under the pointer.</summary>
        private Vector2? PlacementPosition => placementSnap != null ? WorldToMap(new OmsiMapPoint(placementSnap.WorldX, placementSnap.WorldY)) : placementPointer;

        private double PlacementPreviewHeading => placementSnap?.HeadingDegrees ?? placementHeading;

        /// <summary>Starts placement mode: left clicks report positions instead of selecting objects.</summary>
        public void BeginPlacement(string assetPath, double headingDegrees)
        {
            CancelDrag();
            placementGroup = null;
            placementAsset = assetPath;
            PlacementHeading = headingDegrees;
        }

        /// <summary>Starts placing a group: left clicks report where its middle goes; R turns the whole group.</summary>
        internal void BeginGroupPlacement(List<PlacementGroupItem> items, double headingDegrees)
        {
            CancelDrag();
            placementGroup = items;
            placementAsset = items.Count > 0 ? items[0].Asset : null;
            PlacementHeading = headingDegrees;
        }

        /// <summary>Puts the placement preview at the centre of the view, as if the pointer were there; for command-line checks.</summary>
        public void PointPlacementAtCenter()
        {
            SetPlacementPointer(layout.size * 0.5f);
        }

        /// <summary>Clicks where the placement preview stands, as a user would; for command-line checks.</summary>
        public void ClickPlacement()
        {
            if (placementAsset != null && placementPointer.HasValue)
                RequestPlacement(placementPointer.Value, false);
        }

        public void EndPlacement()
        {
            placementAsset = null;
            placementGroup = null;
            placementPointer = null;
            placementSnap = null;
            NotifyPlacementPreview();
            MarkDirtyRepaint();
        }

        public bool IsBuildingRoad => roadMode;

        private bool pickingPoint;
        private readonly List<OmsiMapPoint> placementPoints = new List<OmsiMapPoint>();

        /// <summary>A point of the map was picked for the map's place on the Earth (world metres), after <see cref="BeginPointPick"/>.</summary>
        public event Action<double, double> PointPicked;

        public bool IsPickingPoint => pickingPoint;

        /// <summary>The next click with the left button picks a point of the map instead of selecting or editing.</summary>
        public void BeginPointPick()
        {
            CancelDrag();
            pickingPoint = true;
            MarkDirtyRepaint();
        }

        public void EndPointPick()
        {
            pickingPoint = false;
            MarkDirtyRepaint();
        }

        /// <summary>The points that place the map on the Earth, marked on the ground.</summary>
        public void SetPlacementPoints(IEnumerable<OmsiMapPoint> points)
        {
            placementPoints.Clear();
            if (points != null)
                placementPoints.AddRange(points);
            MarkDirtyRepaint();
        }

        private void DrawPlacementPoints(Painter2D painter)
        {
            if (placementPoints.Count == 0)
                return;
            for (var pass = 0; pass < 2; pass++)
            {
                painter.strokeColor = pass == 0 ? handleFillColor : placementPointColor;
                painter.lineWidth = pass == 0 ? 5f : 2.5f;
                painter.BeginPath();
                foreach (var point in placementPoints)
                    AddPlacementMark(painter, MapToScreen(WorldToMap(point)));
                painter.Stroke();
            }
        }

        private void DrawPlacementPoints3D(Painter2D painter, MapOrbitCamera camera)
        {
            if (placementPoints.Count == 0)
                return;
            var screens = new List<Vector2>();
            foreach (var point in placementPoints)
            {
                var map = WorldToMap(point);
                if (camera.TryProject(new Vector3(map.x, GroundAt(map) + 0.3f, map.y), out var screen))
                    screens.Add(screen);
            }
            for (var pass = 0; pass < 2; pass++)
            {
                painter.strokeColor = pass == 0 ? handleFillColor : placementPointColor;
                painter.lineWidth = pass == 0 ? 5f : 2.5f;
                painter.BeginPath();
                foreach (var screen in screens)
                    AddPlacementMark(painter, screen);
                painter.Stroke();
            }
        }

        /// <summary>A ring with a cross through it.</summary>
        private static void AddPlacementMark(Painter2D painter, Vector2 screen)
        {
            AddCircle(painter, screen, 9f);
            painter.MoveTo(screen + new Vector2(-16f, 0f));
            painter.LineTo(screen + new Vector2(16f, 0f));
            painter.MoveTo(screen + new Vector2(0f, -16f));
            painter.LineTo(screen + new Vector2(0f, 16f));
        }

        /// <summary>Starts road mode: clicks and pointer moves go to the road tool instead of selecting or panning with the left button.</summary>
        public void BeginRoad()
        {
            CancelDrag();
            roadMode = true;
            MarkDirtyRepaint();
        }

        public void EndRoad()
        {
            roadMode = false;
            ClearRoadPreview();
        }

        /// <summary>
        /// The planned road to draw: its pieces as world polylines, whether it can be built, the issues to mark, the spline
        /// end it would snap to and where it starts.
        /// </summary>
        /// <param name="heights">The height of every preview point, for the 3D view; null draws the preview on the ground.</param>
        public void SetRoadPreview(IEnumerable<OmsiMapPoint[]> pieces, bool valid, IEnumerable<OmsiRoadIssue> issues, OmsiMapPoint? snap, OmsiMapPoint? start,
            IReadOnlyList<double[]> heights = null)
        {
            roadPreview.Clear();
            roadPreviewHeights.Clear();
            roadAccent.Clear();
            roadIssues.Clear();
            if (pieces != null)
            {
                var pieceIndex = 0;
                foreach (var piece in pieces)
                {
                    var points = new Vector2[piece.Length];
                    for (var index = 0; index < piece.Length; index++)
                        points[index] = WorldToMap(piece[index]);
                    roadPreview.Add(points);
                    float[] pointHeights = null;
                    if (heights != null && pieceIndex < heights.Count && heights[pieceIndex] != null && heights[pieceIndex].Length == piece.Length)
                    {
                        pointHeights = new float[piece.Length];
                        for (var index = 0; index < piece.Length; index++)
                            pointHeights[index] = (float)heights[pieceIndex][index];
                    }
                    roadPreviewHeights.Add(pointHeights);
                    pieceIndex++;
                }
            }
            if (issues != null)
                foreach (var issue in issues)
                    roadIssues.Add(new KeyValuePair<Vector2, OmsiRoadIssueSeverity>(WorldToMap(new OmsiMapPoint(issue.WorldX, issue.WorldY)), issue.Severity));
            roadPreviewValid = valid;
            roadSnap = snap.HasValue ? WorldToMap(snap.Value) : (Vector2?)null;
            roadStart = start.HasValue ? WorldToMap(start.Value) : (Vector2?)null;
            roadPreviewOverlay.MarkDirtyRepaint();
        }

        /// <summary>
        /// Sets the projected cursor marker of the road tool (a small circle at the target height, with a vertical stem
        /// from the ground in 3D when elevated or sunken); null hides it.
        /// </summary>
        public void SetRoadCursor(OmsiMapPoint? position, double? height = null)
        {
            roadCursor = position.HasValue ? WorldToMap(position.Value) : (Vector2?)null;
            roadCursorHeight = height.HasValue ? (float)height.Value : (float?)null;
            roadPreviewOverlay.MarkDirtyRepaint();
        }

        /// <summary>The connection points of junction objects to draw, replacing those drawn before.</summary>
        public void SetJunctionMarkers(IEnumerable<JunctionMarker> markers)
        {
            junctionMarkers.Clear();
            if (markers != null)
                junctionMarkers.AddRange(markers);
            MarkDirtyRepaint();
        }

        /// <summary>
        /// Shows a round handle on each arm of a junction the editor made, at world positions; dragging one turns that
        /// arm. Null or empty hides them.
        /// </summary>
        /// <param name="points">The handles' world positions; their index is what <see cref="ArmDragStarted"/> reports.</param>
        /// <param name="diamondsFrom">The handles from this index on are drawn as diamonds (a handle that slides instead of turns); the others are round.</param>
        public void SetArmHandles(IEnumerable<OmsiMapPoint> points, int diamondsFrom = int.MaxValue)
        {
            armHandles.Clear();
            armDiamondsFrom = diamondsFrom;
            if (points != null)
                armHandles.AddRange(points);
            MarkDirtyRepaint();
        }

        /// <summary>
        /// The anchors the markings tool offers, as world points with heights, replacing those drawn before; null clears them.
        /// <paramref name="hovered"/> and <paramref name="picked"/> are indices into them, or -1.
        /// </summary>
        public void SetMarkingAnchors(IList<OmsiMapPoint> points, IList<double> heights, int hovered, int picked, IList<MarkingAnchorKind> kinds = null)
        {
            markingAnchors.Clear();
            markingAnchorKinds.Clear();
            if (points != null)
                for (var index = 0; index < points.Count; index++)
                {
                    var map = WorldToMap(points[index]);
                    markingAnchors.Add(new Vector3(map.x, heights != null && index < heights.Count ? (float)heights[index] : float.NaN, map.y));
                    markingAnchorKinds.Add(kinds != null && index < kinds.Count ? kinds[index] : MarkingAnchorKind.Anchor);
                }
            hoveredAnchor = hovered;
            pickedAnchor = picked;
            roadPreviewOverlay.MarkDirtyRepaint();
        }

        /// <summary>
        /// Marks where a marking point would snap to: a crosshair at the target with a short guide line along the place it lies on, in
        /// the direction given as a world offset; null clears it.
        /// </summary>
        public void SetMarkingSnapTarget(OmsiMapPoint? target, double directionX, double directionY)
        {
            if (!target.HasValue)
                markingSnapTarget = null;
            else
            {
                markingSnapTarget = WorldToMap(target.Value);
                var direction = WorldToMap(new OmsiMapPoint(target.Value.X + directionX, target.Value.Y + directionY)) - markingSnapTarget.Value;
                markingSnapDirection = direction.sqrMagnitude > 1e-12f ? direction.normalized : Vector2.zero;
            }
            MarkDirtyRepaint();
        }

        /// <summary>The marking point under a screen position within a few pixels, the nearest, as its place among the anchors, or -1.</summary>
        private int MarkingPointAt(Vector2 screen)
        {
            var best = -1;
            var bestDistance = 10f;
            for (var index = 0; index < markingAnchors.Count && index < markingAnchorKinds.Count; index++)
            {
                if (markingAnchorKinds[index] == MarkingAnchorKind.Anchor)
                    continue;
                var distance = Vector2.Distance(screen, MapToScreen(new Vector2(markingAnchors[index].x, markingAnchors[index].z)));
                if (distance <= bestDistance)
                {
                    best = index;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>Dashed construction lines for the road tool as world polylines, replacing those drawn before; null clears them.</summary>
        /// <param name="dots">Marks the inner points, such as a curve's control point; false for lines drawn as many points.</param>
        /// <param name="heights">Heights of the lines' points in the 3D view, by line; null, or a line without them, for the ground.</param>
        public void SetRoadGuides(IEnumerable<OmsiMapPoint[]> lines, bool dots = true, IReadOnlyList<double[]> heights = null)
        {
            roadGuides.Clear();
            roadGuideHeights.Clear();
            roadGuideDots = dots;
            if (lines != null)
                foreach (var line in lines)
                {
                    var points = new Vector2[line.Length];
                    for (var index = 0; index < line.Length; index++)
                        points[index] = WorldToMap(line[index]);
                    float[] pointHeights = null;
                    var lineIndex = roadGuides.Count;
                    if (heights != null && lineIndex < heights.Count && heights[lineIndex] != null && heights[lineIndex].Length == line.Length)
                        pointHeights = Array.ConvertAll(heights[lineIndex], height => (float)height);
                    roadGuides.Add(points);
                    roadGuideHeights.Add(pointHeights);
                }
            roadPreviewOverlay.MarkDirtyRepaint();
        }

        /// <summary>Pieces of the road preview to draw in the accent colour instead of the preview colour (such as the selected stop of the line tool); null for none. Call after <see cref="SetRoadPreview"/>, which clears them.</summary>
        public void SetRoadPreviewAccent(IEnumerable<OmsiMapPoint[]> pieces)
        {
            roadAccent.Clear();
            if (pieces != null)
                foreach (var piece in pieces)
                {
                    var points = new Vector2[piece.Length];
                    for (var index = 0; index < piece.Length; index++)
                        points[index] = WorldToMap(piece[index]);
                    roadAccent.Add(points);
                }
            roadPreviewOverlay.MarkDirtyRepaint();
        }

        public void ClearRoadPreview()
        {
            roadAccent.Clear();
            roadGuides.Clear();
            roadGuideHeights.Clear();
            markingAnchors.Clear();
            markingAnchorKinds.Clear();
            markingSnapTarget = null;
            roadPreview.Clear();
            roadPreviewHeights.Clear();
            roadIssues.Clear();
            roadSnap = null;
            roadStart = null;
            roadCursor = null;
            roadCursorHeight = null;
            roadPreviewOverlay.MarkDirtyRepaint();
        }

        /// <summary>The spline drawn as selected, or null.</summary>
        public void SetSelectedSpline(OmsiSplineRecord spline)
        {
            selectedSpline = spline;
            moreSelectedSplines.Clear();
            MarkDirtyRepaint();
        }

        // Splines chosen with Ctrl besides the selected one, drawn like it without handles.
        private readonly List<OmsiSplineRecord> moreSelectedSplines = new List<OmsiSplineRecord>();

        /// <summary>The splines chosen with Ctrl+click besides the selected spline; null or empty for none.</summary>
        public void SetMoreSelectedSplines(IEnumerable<OmsiSplineRecord> splines)
        {
            moreSelectedSplines.Clear();
            if (splines != null)
                moreSelectedSplines.AddRange(splines);
            MarkDirtyRepaint();
        }

        /// <summary>A spline was clicked with Ctrl: it should join the selected splines or leave them.</summary>
        public event Action<OmsiTileSummary, OmsiSplineRecord> SplineToggled;

        /// <summary>Draws the splines again after splines were built, deleted, undone or redone.</summary>
        public void RefreshSplines()
        {
            StartSplineCache();
            MarkDirtyRepaint();
        }

        /// <summary>Replaces only the buckets owned by changed tiles.</summary>
        public void RefreshSplines(IReadOnlyList<OmsiTileSummary> changedTiles)
        {
            if (changedTiles == null || summary == null)
            {
                RefreshSplines();
                return;
            }
            CompleteSplineCache();
            if (splineCacheTask != null)
            {
                foreach (var tile in changedTiles)
                    pendingSplineTiles[(tile.X, tile.Y)] = tile;
                return;
            }
            var changed = new HashSet<(int X, int Y)>();
            var affectedBuckets = new HashSet<(int X, int Y)>();
            foreach (var tile in changedTiles)
            {
                var key = (tile.X, tile.Y);
                changed.Add(key);
                if (!splinesByTile.TryGetValue(key, out var previous))
                    continue;
                foreach (var path in previous)
                {
                    splineByRecord.Remove(path.Record);
                    foreach (var bucket in path.Buckets)
                        affectedBuckets.Add(bucket);
                }
                splinesByTile.Remove(key);
            }
            foreach (var key in affectedBuckets)
            {
                var bucket = splineBuckets[key];
                bucket.Paths.RemoveAll(path => changed.Contains((path.Tile.X, path.Tile.Y)));
                bucket.Rules.RemoveAll(path => changed.Contains((path.Tile.X, path.Tile.Y)));
                if (bucket.Paths.Count == 0)
                    splineBuckets.Remove(key);
            }
            foreach (var tile in changedTiles)
                foreach (var record in tile.Splines)
                {
                    var path = BuildSplinePath(tile, record, record, tileSize, originX, originY, record.Rules.Count > 0);
                    if (path != null)
                        IndexSpline(path);
                }
            MarkDirtyRepaint();
        }

        private Vector2 WorldToMap(OmsiMapPoint point)
        {
            return new Vector2((float)(point.X - originX), (float)(point.Y - originY));
        }

        public void SetMap(OmsiMapSummary map, bool keepView)
        {
            summary = map;
            tileSize = map?.TileSizeMeters ?? 300.0;
            CancelDrag();
            BuildCaches();
            BuildTilePlaces();
            borderTile = null;
            objectTilesByAsset.Clear();
            foreach (var tile in tileByPosition.Values)
                foreach (var item in tile.Objects)
                    IndexObjectAsset(tile, item.AssetPath);
            // Routes are relative to the origin of the map they were built for.
            SetRoutes(null);
            // So are the switch branches and marks; the shell draws them again for the new map.
            switchBranches.Clear();
            routeSwitchMarks.Clear();
            objectsByTileOutdated = true;
            if (!keepView || !hasView)
                FitToMap();
            MarkDirtyRepaint();
        }

        /// <param name="tile">The highlighted tile.</param>
        /// <param name="items">The selected objects; the last one is the primary object.</param>
        public void SetSelection(OmsiTileSummary tile, IReadOnlyList<MapSelectionItem> items)
        {
            selectedTile = tile;
            selection.Clear();
            selectedRecords.Clear();
            if (items != null)
            {
                foreach (var item in items)
                {
                    selection.Add(item);
                    selectedRecords.Add(item.Record);
                }
            }
            selectedObject = selection.Count > 0 ? selection[selection.Count - 1].Record : null;
            MarkDirtyRepaint();
        }

        /// <summary>Shows the stops and the lanes the timetable lines drive, in the view from above.</summary>
        public bool ShowRoutes
        {
            get => showRoutes;
            set
            {
                showRoutes = value;
                MarkDirtyRepaint();
            }
        }

        /// <summary>Takes the routes of the loaded map; null removes them.</summary>
        public void SetRoutes(OmsiTimetableRoutes routes)
        {
            routeLanes.Clear();
            routeStops.Clear();
            routeLineStops.Clear();
            routeLineNames.Clear();
            highlightedLine = -1;
            if (routes != null && summary != null)
            {
                var lanes = new Dictionary<OmsiMapPoint[], RouteLane>();
                for (var line = 0; line < routes.Lines.Count; line++)
                {
                    routeLineNames.Add(routes.Lines[line].Name);
                    routeLineStops.Add(routes.Lines[line].StopIds);
                    foreach (var path in routes.Lines[line].Paths)
                    {
                        // Lines that share a lane share its points, so the lane is converted and drawn once.
                        if (!lanes.TryGetValue(path, out var lane))
                        {
                            var points = new Vector2[path.Length];
                            for (var index = 0; index < path.Length; index++)
                                points[index] = new Vector2((float)(path[index].X - originX), (float)(path[index].Y - originY));
                            lane = new RouteLane { Points = points, Bounds = Bounds(points), Lines = new HashSet<int>() };
                            lanes.Add(path, lane);
                            routeLanes.Add(lane);
                        }
                        lane.Lines.Add(line);
                    }
                }
                foreach (var stop in routes.Stops)
                    routeStops.Add(new RouteStop
                    {
                        Position = new Vector2((float)(stop.Position.X - originX), (float)(stop.Position.Y - originY)), Name = stop.Name, ObjectId = stop.ObjectId
                    });
            }
            MarkDirtyRepaint();
        }

        /// <summary>Draws one line above the others and names its stops further out; null or an unknown name shows all alike.</summary>
        public void HighlightLine(string name)
        {
            highlightedLine = name == null ? -1 : routeLineNames.IndexOf(name);
            MarkDirtyRepaint();
        }

        private static Rect Bounds(Vector2[] points)
        {
            var minimum = points[0];
            var maximum = points[0];
            foreach (var point in points)
            {
                minimum = Vector2.Min(minimum, point);
                maximum = Vector2.Max(maximum, point);
            }
            return Rect.MinMaxRect(minimum.x, minimum.y, maximum.x, maximum.y);
        }

        /// <summary>Draws again after objects changed: moved, turned, placed or deleted.</summary>
        public void Refresh()
        {
            objectsByTileOutdated = true;
            MarkDirtyRepaint();
        }

        /// <summary>The objects by tile, built again when objects or outlines changed since the last redraw.</summary>
        private IEnumerable<TileObjects> ObjectsByTile()
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasObjectsByTile))
            {
                if (objectsByTileOutdated)
                {
                    objectsByTileOutdated = false;
                    objectsByTile.Clear();
                    objectTilesByAsset.Clear();
                    if (summary != null)
                        foreach (var tile in summary.Tiles)
                            BuildTileObjects(tile);
                }
                return objectsByTile.Values;
            }
        }

        private void IndexObjectAsset(OmsiTileSummary tile, string asset)
        {
            if (asset == null)
                return;
            if (!objectTilesByAsset.TryGetValue(asset, out var tiles))
                objectTilesByAsset.Add(asset, tiles = new HashSet<OmsiTileSummary>());
            tiles.Add(tile);
        }

        private void BuildTileObjects(OmsiTileSummary tile)
        {
            var key = (tile.X, tile.Y);
            if (objectsByTile.TryGetValue(key, out var old))
                foreach (var item in old.Records)
                    if (item.AssetPath != null && objectTilesByAsset.TryGetValue(item.AssetPath, out var owners))
                        owners.Remove(tile);
            var group = new TileObjects { Tile = tile, Records = tile.Objects.ToArray(), Footprints = new Footprint[tile.Objects.Count] };
            var modelLess = new List<OmsiObjectRecord>();
            var footprintOf = new Dictionary<string, Footprint>(StringComparer.Ordinal);
            var modelOf = new Dictionary<string, bool>(StringComparer.Ordinal);
            var bounds = TileRect(tile);
            for (var index = 0; index < group.Records.Length; index++)
            {
                var item = group.Records[index];
                var asset = item.AssetPath;
                Footprint footprint = null;
                if (asset != null && !footprintOf.TryGetValue(asset, out footprint))
                {
                    footprints.TryGetValue(asset, out footprint);
                    footprintOf[asset] = footprint;
                }
                group.Footprints[index] = footprint;
                var modeled = false;
                if (asset != null && !modelOf.TryGetValue(asset, out modeled))
                {
                    modeled = hasModel != null && hasModel(asset);
                    modelOf[asset] = modeled;
                }
                if (!modeled)
                    modelLess.Add(item);
                IndexObjectAsset(tile, asset);
                var position = ToMap(tile, item.LocalX, item.LocalY);
                var radius = footprint?.Radius ?? 0f;
                bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, position.x - radius), Mathf.Min(bounds.yMin, position.y - radius),
                    Mathf.Max(bounds.xMax, position.x + radius), Mathf.Max(bounds.yMax, position.y + radius));
            }
            group.Bounds = bounds;
            group.ModelLess = modelLess.ToArray();
            objectsByTile[key] = group;
        }

        public void RefreshObjects(IReadOnlyList<OmsiTileSummary> changedTiles)
        {
            if (changedTiles == null)
            {
                Refresh();
                return;
            }
            // A pending full invalidation already includes these changes on the next draw.
            if (!objectsByTileOutdated)
                foreach (var tile in changedTiles)
                    BuildTileObjects(tile);
            MarkDirtyRepaint();
        }

        /// <summary>
        /// True when a tile's objects may be in view. While objects are dragged they leave their tile's bounds, so then
        /// every tile counts.
        /// </summary>
        private bool MayBeVisible(TileObjects group, Rect visible, TileVisibilityWindow window)
        {
            return window.ContainsTile(group.Tile.X, group.Tile.Y) &&
                (dragMode == DragMode.Move || activeArrow != MoveAxis.None || group.Bounds.Overlaps(visible));
        }

        /// <summary>Object outlines by asset path, as the outline catalog computed them; null clears them.</summary>
        public void SetOutlines(IReadOnlyDictionary<string, OmsiObjectOutline> outlines)
        {
            var prepared = new Dictionary<string, Footprint>(StringComparer.OrdinalIgnoreCase);
            if (outlines != null)
                foreach (var pair in outlines)
                {
                    var footprint = BuildFootprint(pair.Value);
                    if (footprint != null)
                        prepared[pair.Key] = footprint;
                }
            SetPreparedOutlines(prepared);
        }

        internal static Footprint BuildFootprint(OmsiObjectOutline outline)
        {
            var hull = outline?.Points;
            if (hull == null || hull.Length < 2)
                return null;
            var contours = outline.Contours.Count > 0 ? outline.Contours : new[] { hull };
            var footprint = new Footprint { Contours = new Vector2[contours.Count][], IsTree = outline.Source == OmsiOutlineSource.Tree };
            footprint.Hull = new Vector2[hull.Length];
            for (var index = 0; index < hull.Length; index++)
                footprint.Hull[index] = new Vector2((float)hull[index].X, (float)hull[index].Y);
            footprint.HullContours = new[] { footprint.Hull };
            var signedArea = 0f;
            for (var contour = 0; contour < contours.Count; contour++)
            {
                var points = new Vector2[contours[contour].Length];
                for (var index = 0; index < points.Length; index++)
                {
                    points[index] = new Vector2((float)contours[contour][index].X, (float)contours[contour][index].Y);
                    footprint.Radius = Mathf.Max(footprint.Radius, points[index].magnitude);
                }
                footprint.Contours[contour] = points;
                signedArea += PolygonArea(points);
            }
            footprint.Area = Mathf.Abs(signedArea);
            return footprint;
        }

        public void SetPreparedOutlines(IReadOnlyDictionary<string, Footprint> outlines)
        {
            footprints.Clear();
            if (outlines != null)
                foreach (var pair in outlines)
                    if (pair.Value != null)
                    {
                        pair.Value.HasModel = hasModel != null && hasModel(pair.Key);
                        footprints[pair.Key] = pair.Value;
                    }
            objectsByTileOutdated = true;
            MarkDirtyRepaint();
        }

        public void AddOutline(string key, Footprint footprint)
        {
            if (key == null || footprint == null)
                return;
            footprint.HasModel = hasModel != null && hasModel(key);
            footprints[key] = footprint;
            if (!objectsByTileOutdated && objectTilesByAsset.TryGetValue(key, out var tiles))
                foreach (var tile in new List<OmsiTileSummary>(tiles))
                    BuildTileObjects(tile);
            MarkDirtyRepaint();
        }

        public int OutlineCount => footprints.Count;

        private static float PolygonArea(Vector2[] points)
        {
            var area = 0f;
            for (int index = 0, previous = points.Length - 1; index < points.Length; previous = index++)
                area += points[previous].x * points[index].y - points[index].x * points[previous].y;
            return area * 0.5f;
        }

        /// <summary>
        /// Object frame to map: OMSI headings turn clockwise, so a local point (x right, y forward) rotates by
        /// -heading around the object position.
        /// </summary>
        private static Vector2 ObjectToMap(Vector2 local, Vector2 position, float sin, float cos)
        {
            return new Vector2(position.x + local.x * cos + local.y * sin, position.y - local.x * sin + local.y * cos);
        }

        /// <summary>Shows the whole map: from above fitted to the view, in 3D from a distance that takes it in.</summary>
        public void FitToMap()
        {
            if (ThreeDimensional)
            {
                if (summary == null || mapBounds.width <= 0f)
                    return;
                OrbitTarget = mapBounds.center;
                OrbitHeight = GroundHeight != null ? GroundHeight(OrbitTarget) : 0f;
                SetOrbit(OrbitYaw, Mathf.Max(OrbitPitch, 40f), Mathf.Max(mapBounds.width, mapBounds.height) * 1.2f);
                return;
            }

            var size = layout.size;
            if (summary == null || mapBounds.width <= 0f || float.IsNaN(size.x) || size.x < 10f || size.y < 10f)
            {
                hasView = false;
                return;
            }

            // Fit into the part of the view that panels leave free and centre the map there.
            const float margin = 24f;
            var free = new Vector2(Mathf.Max(50f, size.x - FitInsets.x - FitInsets.z), Mathf.Max(50f, size.y - FitInsets.y - FitInsets.w));
            metersPerPixel = Mathf.Max(mapBounds.width / Mathf.Max(1f, free.x - margin * 2f),
                mapBounds.height / Mathf.Max(1f, free.y - margin * 2f));
            center = mapBounds.center + new Vector2((FitInsets.z - FitInsets.x) * 0.5f, (FitInsets.y - FitInsets.w) * 0.5f) * metersPerPixel;
            hasView = true;
            isFitted = true;
            MarkDirtyRepaint();
        }

        /// <summary>Zooms around the element centre, in 3D towards the point the camera looks at; a factor above 1 zooms in.</summary>
        public void Zoom(float factor)
        {
            if (ThreeDimensional)
            {
                if (factor > 0f)
                    SetOrbit(OrbitYaw, OrbitPitch, OrbitDistance / factor);
                return;
            }
            ZoomAround(layout.size * 0.5f, factor);
        }

        /// <summary>Centres the view on a tile-local position at the given scale.</summary>
        public void ShowArea(OmsiTileSummary tile, double localX, double localY, float viewMetersPerPixel)
        {
            if (tile == null || viewMetersPerPixel <= 0f)
                return;
            center = ToMap(tile, localX, localY);
            metersPerPixel = viewMetersPerPixel;
            hasView = true;
            isFitted = false;
            MarkDirtyRepaint();
        }

        /// <summary>Centres the view on an object, or on a tile without one; in 3D the camera turns to it and comes close to an object.</summary>
        public void CenterOn(OmsiTileSummary tile, OmsiObjectRecord item)
        {
            if (tile == null)
                return;
            if (ThreeDimensional)
            {
                OrbitTarget = item != null ? ToMap(tile, item.LocalX, item.LocalY) : ToMap(tile, tileSize * 0.5, tileSize * 0.5);
                OrbitHeight = GroundHeight != null ? GroundHeight(OrbitTarget) : 0f;
                SetOrbit(OrbitYaw, OrbitPitch, item != null ? Mathf.Min(OrbitDistance, 60f) : Mathf.Max(OrbitDistance, (float)tileSize * 1.2f));
                return;
            }
            center = item != null
                ? ToMap(tile, item.LocalX, item.LocalY)
                : ToMap(tile, tileSize * 0.5, tileSize * 0.5);
            if (item != null && metersPerPixel > 0.5f)
                metersPerPixel = 0.5f;
            hasView = true;
            isFitted = false;
            MarkDirtyRepaint();
        }

        private void BuildCaches()
        {
            tileByPosition.Clear();
            mapBounds = Rect.zero;
            originX = originY = 0;
            if (summary != null && summary.Tiles.Count > 0)
            {
                var minX = int.MaxValue;
                var minY = int.MaxValue;
                var maxX = int.MinValue;
                var maxY = int.MinValue;
                foreach (var tile in summary.Tiles)
                {
                    tileByPosition[(tile.X, tile.Y)] = tile;
                    minX = Math.Min(minX, tile.X);
                    minY = Math.Min(minY, tile.Y);
                    maxX = Math.Max(maxX, tile.X);
                    maxY = Math.Max(maxY, tile.Y);
                }
                originX = minX * tileSize;
                originY = minY * tileSize;
                mapBounds = new Rect(0f, 0f, (float)((maxX - minX + 1) * tileSize), (float)((maxY - minY + 1) * tileSize));
            }
            StartSplineCache();
        }

        private void StartSplineCache()
        {
            var generation = ++splineGeneration;
            splineCachePoll?.Pause();
            splineByRecord.Clear();
            splineBuckets.Clear();
            splinesByTile.Clear();
            pendingSplineTiles.Clear();
            splineExtents.Clear();
            maximumSplineReach = 0f;
            var input = new List<SplineInput>();
            if (summary != null)
                foreach (var tile in summary.Tiles)
                {
                    var tileSnapshot = SnapshotCanvasRecord(tile);
                    foreach (var record in tile.Splines)
                        input.Add(new SplineInput { Tile = tile, TileSnapshot = tileSnapshot, Record = record,
                            Snapshot = SnapshotCanvasRecord(record), HasRules = record.Rules.Count > 0 });
                }
            var size = tileSize;
            var x = originX;
            var y = originY;
            splineCacheTask = Task.Run(() =>
            {
                var result = new List<SplinePath>(input.Count);
                foreach (var item in input)
                {
                    var path = BuildSplinePath(item.TileSnapshot, item.Snapshot, item.Record, size, x, y, item.HasRules);
                    if (path == null)
                        continue;
                    path.Tile = item.Tile;
                    result.Add(path);
                }
                return result;
            });
            if (Application.isBatchMode || Array.IndexOf(Environment.GetCommandLineArgs(), "-screenshot") >= 0)
                CompleteSplineCache(true);
            else
                splineCachePoll = schedule.Execute(() =>
                {
                    if (generation != splineGeneration)
                        return;
                    if (splineCacheTask != null && splineCacheTask.IsCompleted)
                        CompleteSplineCache();
                }).Every(16);
        }

        private void CompleteSplineCache(bool wait = false)
        {
            var task = splineCacheTask;
            if (task == null || !wait && !task.IsCompleted)
                return;
            var generation = splineGeneration;
            splineCacheTask = null;
            splineCachePoll?.Pause();
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (generation != splineGeneration)
                    return;
                foreach (var path in result)
                    if (!pendingSplineTiles.ContainsKey((path.Tile.X, path.Tile.Y)))
                        IndexSpline(path);
                foreach (var tile in pendingSplineTiles.Values)
                    foreach (var record in tile.Splines)
                    {
                        var path = BuildSplinePath(tile, record, record, tileSize, originX, originY, record.Rules.Count > 0);
                        if (path != null)
                            IndexSpline(path);
                    }
                pendingSplineTiles.Clear();
                MarkDirtyRepaint();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                throw;
            }
        }

        private static SplinePath BuildSplinePath(OmsiTileSummary tile, OmsiSplineRecord snapshot, OmsiSplineRecord record,
            double size, double x, double y, bool hasRules)
        {
            var world = OmsiMapGeometry.BuildSplinePolyline(tile, snapshot, size);
            if (world.Length < 2)
                return null;
            var points = new Vector2[world.Length];
            var heights = new float[world.Length];
            for (var index = 0; index < world.Length; index++)
            {
                points[index] = new Vector2((float)(world[index].X - x), (float)(world[index].Y - y));
                heights[index] = (float)snapshot.HeightAt(snapshot.LengthMeters * index / (world.Length - 1));
            }
            return new SplinePath { Tile = tile, Record = record, AssetPath = snapshot.AssetPath, Points = points,
                Bounds = Bounds(points), HasRules = hasRules, StartHeight = (float)snapshot.Height,
                EndHeight = (float)snapshot.EndHeight, Heights = heights, TrafficLabelPoint = world[world.Length / 2] };
        }

        private void CacheSplineExtent(string asset)
        {
            if (splineExtent != null && !splineExtents.ContainsKey(asset))
            {
                var extent = splineExtent(asset);
                splineExtents[asset] = extent;
                if (extent.HasValue)
                    maximumSplineReach = Mathf.Max(maximumSplineReach, Mathf.Max(Mathf.Abs(extent.Value.x), Mathf.Abs(extent.Value.y)));
            }
        }

        private void IndexSpline(SplinePath path)
        {
            var asset = path.AssetPath ?? string.Empty;
            CacheSplineExtent(asset);
            splineLineKinds.TryGetValue(asset, out path.LineKind);
            splineByRecord[path.Record] = path;
            var owner = (path.Tile.X, path.Tile.Y);
            if (!splinesByTile.TryGetValue(owner, out var owned))
                splinesByTile.Add(owner, owned = new List<SplinePath>());
            owned.Add(path);
            var keys = new List<(int, int)>();
            var minX = (int)Math.Floor((path.Bounds.xMin + originX) / tileSize);
            var minY = (int)Math.Floor((path.Bounds.yMin + originY) / tileSize);
            var maxX = (int)Math.Floor((path.Bounds.xMax + originX) / tileSize);
            var maxY = (int)Math.Floor((path.Bounds.yMax + originY) / tileSize);
            for (var x = minX; x <= maxX; x++)
                for (var y = minY; y <= maxY; y++)
                {
                    var key = (x, y);
                    if (!splineBuckets.TryGetValue(key, out var bucket))
                        splineBuckets.Add(key, bucket = new SplineBucket());
                    bucket.Paths.Add(path);
                    bucket.MinimumHeight = Mathf.Min(bucket.MinimumHeight, Mathf.Min(path.StartHeight, path.EndHeight));
                    bucket.MaximumHeight = Mathf.Max(bucket.MaximumHeight, Mathf.Max(path.StartHeight, path.EndHeight));
                    if (path.HasRules)
                        bucket.Rules.Add(path);
                    keys.Add(key);
                }
            path.Buckets = keys.ToArray();
        }

        private static bool Touches(Rect a, Rect b)
        {
            return a.xMin <= b.xMax && a.xMax >= b.xMin && a.yMin <= b.yMax && a.yMax >= b.yMin;
        }

        private IEnumerable<SplinePath> QuerySplines(Rect area, TileVisibilityWindow window, bool rulesOnly = false)
        {
            if (splineCacheTask != null && splineCacheTask.IsCompleted)
                CompleteSplineCache();
            var version = ++splineQueryVersion;
            var minX = (int)Math.Floor((area.xMin + originX) / tileSize);
            var minY = (int)Math.Floor((area.yMin + originY) / tileSize);
            var maxX = (int)Math.Floor((area.xMax + originX) / tileSize);
            var maxY = (int)Math.Floor((area.yMax + originY) / tileSize);
            for (var x = minX; x <= maxX; x++)
                for (var y = minY; y <= maxY; y++)
                {
                    if (!splineBuckets.TryGetValue((x, y), out var bucket))
                        continue;
                    foreach (var path in rulesOnly ? bucket.Rules : bucket.Paths)
                    {
                        if (path.QueryVersion == version)
                            continue;
                        path.QueryVersion = version;
                        if (window.ContainsTile(path.Tile.X, path.Tile.Y) && Touches(path.Bounds, area))
                            yield return path;
                    }
                }
        }

        private IEnumerable<SplinePath> ProjectedSplines(MapOrbitCamera camera, Rect screenBox, TileVisibilityWindow window)
        {
            var version = ++splineQueryVersion;
            foreach (var pair in splineBuckets)
            {
                var minHeight = pair.Value.MinimumHeight;
                var maxHeight = pair.Value.MaximumHeight;
                var min = new Vector2(float.MaxValue, float.MaxValue);
                var max = new Vector2(float.MinValue, float.MinValue);
                var crossesNearPlane = false;
                for (var corner = 0; corner < 8; corner++)
                {
                    var point = new Vector3((float)((pair.Key.X + (corner & 1)) * tileSize - originX),
                        (corner & 4) == 0 ? minHeight : maxHeight,
                        (float)((pair.Key.Y + ((corner >> 1) & 1)) * tileSize - originY));
                    if (!camera.TryProject(point, out var screen))
                    {
                        crossesNearPlane = true;
                        break;
                    }
                    min = Vector2.Min(min, screen);
                    max = Vector2.Max(max, screen);
                }
                if (!crossesNearPlane && !Touches(Rect.MinMaxRect(min.x, min.y, max.x, max.y), screenBox))
                    continue;
                foreach (var path in pair.Value.Paths)
                {
                    if (path.QueryVersion == version || !window.ContainsTile(path.Tile.X, path.Tile.Y))
                        continue;
                    path.QueryVersion = version;
                    yield return path;
                }
            }
        }

        private Vector2 ToMap(OmsiTileSummary tile, double localX, double localY)
        {
            return new Vector2((float)(tile.X * tileSize + localX - originX), (float)(tile.Y * tileSize + localY - originY));
        }

        private Vector2 MapToScreen(Vector2 map)
        {
            var size = layout.size;
            return new Vector2(size.x * 0.5f + (map.x - center.x) / metersPerPixel,
                size.y * 0.5f - (map.y - center.y) / metersPerPixel);
        }

        private Vector2 ScreenToMap(Vector2 screen)
        {
            var size = layout.size;
            return new Vector2(center.x + (screen.x - size.x * 0.5f) * metersPerPixel,
                center.y - (screen.y - size.y * 0.5f) * metersPerPixel);
        }

        /// <summary>Visible map area in map-relative metres, slightly enlarged so markers at the edge are drawn.</summary>
        private Rect VisibleMapRect(float marginPixels)
        {
            var size = layout.size;
            var topLeft = ScreenToMap(new Vector2(-marginPixels, -marginPixels));
            var bottomRight = ScreenToMap(new Vector2(size.x + marginPixels, size.y + marginPixels));
            return Rect.MinMaxRect(topLeft.x, bottomRight.y, bottomRight.x, topLeft.y);
        }

        private Rect TileRect(OmsiTileSummary tile)
        {
            return new Rect((float)(tile.X * tileSize - originX), (float)(tile.Y * tileSize - originY), (float)tileSize, (float)tileSize);
        }

        /// <summary>Updates the visibility radius (0 = unlimited) and whether top-down is also limited.</summary>
        public void SetVisibilityLimit(int radiusTiles, bool limitTopDown)
        {
            var normalized = TileVisibilitySettings.NormalizeRadius(radiusTiles);
            if (visibilityRadiusTiles == normalized && visibilityLimitTopDown == limitTopDown)
                return;
            visibilityRadiusTiles = normalized;
            visibilityLimitTopDown = limitTopDown;
            MarkDirtyRepaint();
        }

        internal TileVisibilityWindow CurrentVisibilityWindow()
        {
            if (summary == null || !hasView)
                return TileVisibilityWindow.Unlimited;
            var viewCenter = ThreeDimensional ? OrbitTarget : center;
            return TileVisibilityWindow.FromView(viewCenter.x, viewCenter.y, originX, originY, tileSize,
                visibilityRadiusTiles, ThreeDimensional || visibilityLimitTopDown);
        }

        private bool TryClipRectToVisibility(Rect area, TileVisibilityWindow window, out Rect clipped)
        {
            clipped = area;
            if (window.TryGetBounds(originX, originY, tileSize, out var minX, out var minY, out var maxX, out var maxY))
            {
                clipped = Rect.MinMaxRect((float)Math.Max(area.xMin, minX), (float)Math.Max(area.yMin, minY),
                    (float)Math.Min(area.xMax, maxX), (float)Math.Min(area.yMax, maxY));
            }
            return clipped.width > 0f && clipped.height > 0f;
        }

        private bool IsPointInVisibility(OmsiMapPoint point, TileVisibilityWindow window)
        {
            if (!window.TryGetBounds(originX, originY, tileSize, out var minX, out var minY, out var maxX, out var maxY))
                return true;
            var mapX = point.X - originX;
            var mapY = point.Y - originY;
            return mapX >= minX && mapX < maxX && mapY >= minY && mapY < maxY;
        }

        private void Draw(MeshGenerationContext context)
        {
            if (summary == null || !hasView)
                return;
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasRedraw))
            {
                CheckViewChanged();
                if (ThreeDimensional)
                {
                    Draw3D(context.painter2D);
                    DrawSwitchTexts3D(context);
                    if (HasRoadPreviewContent)
                        roadPreviewOverlay.MarkDirtyRepaint();
                    return;
                }

                var watch = System.Diagnostics.Stopwatch.StartNew();
                var window = CurrentVisibilityWindow();
                var viewport = VisibleMapRect(16f);
                var hasVisibleArea = TryClipRectToVisibility(viewport, window, out var visible);
                var painter = context.painter2D;
                if (hasVisibleArea)
                {
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasTiles2D))
                        DrawTiles(painter, visible, window);
                }
                DrawSelectedTile(painter);
                var tilesDone = watch.Elapsed.TotalMilliseconds;
                if (hasVisibleArea)
                {
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasOutlines))
                        DrawOutlines(painter, visible, window);
                }
                var outlinesDone = watch.Elapsed.TotalMilliseconds;
                if (hasVisibleArea)
                {
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasSplines2D))
                        DrawSplines(painter, visible, window);
                }
                var splinesDone = watch.Elapsed.TotalMilliseconds;
                if (hasVisibleArea)
                {
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasObjects))
                        DrawObjects(context, painter, visible, window);
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasPaths2D))
                        DrawPaths(painter, visible);
                }
                DrawHighlightedPaths(painter);
                DrawSignalMovements(painter);
                DrawTrafficHighlight(painter);
                DrawPriorityHandles(painter);
                DrawLaneEnds(painter);
                if (hasVisibleArea)
                {
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasRoutes2D))
                        DrawRoutes(context, painter, visible);
                }
                DrawSelectedSpline(painter);
                DrawRoad(painter, hasVisibleArea ? visible : (Rect?)null, window);
                // The signs of the road pieces lie over the selection and the road cursor, which would cross them.
                if (hasVisibleArea)
                    DrawTrafficLabels(painter, visible, window);
                DrawPlacementPoints(painter);
                DrawJunctionMarkers(painter, viewport, window);
                DrawArmHandles(painter);
                DrawTileAdders(painter);
                var objectsDone = watch.Elapsed.TotalMilliseconds;
                DrawSelection(painter);
                // Over the selection, so the signal of a route stays in view when it is the object selected.
                DrawSignalRoutes(painter, viewport);
                DrawSwitchBranches(painter);
                DrawRouteSwitchMarks(painter);
                DrawSwitchTexts(context);
                DrawArrows(painter);
                DrawPlacement(painter);
                DrawBox(painter);
                if (HasRoadPreviewContent)
                    roadPreviewOverlay.MarkDirtyRepaint();

                // Report slow redraws once per new maximum, so large maps can be diagnosed from the player log.
                var milliseconds = (float)watch.Elapsed.TotalMilliseconds;
                LastDrawMilliseconds = milliseconds;
                DrawCount++;
                if (milliseconds > 50f && milliseconds > slowestDrawMilliseconds * 1.5f)
                {
                    slowestDrawMilliseconds = milliseconds;
                    Debug.LogWarning("Map view redraw took " + milliseconds.ToString("0") + " ms at " + metersPerPixel.ToString("0.###") + " m/px: tiles " +
                                     tilesDone.ToString("0") + ", outlines " + (outlinesDone - tilesDone).ToString("0") + ", splines " +
                                     (splinesDone - outlinesDone).ToString("0") + ", objects " + (objectsDone - splinesDone).ToString("0") + ", rest " +
                                     (milliseconds - objectsDone).ToString("0") + " ms.");
                }
            }
        }

        private void DrawTiles(Painter2D painter, Rect visible, TileVisibilityWindow window)
        {
            foreach (var tile in summary.Tiles)
            {
                var rect = TileRect(tile);
                if (!window.ContainsTile(tile.X, tile.Y) || !rect.Overlaps(visible) || tile.IsAvailable && (TexturedView || ContourLinesBelow))
                    continue;
                painter.fillColor = tile.IsAvailable ? tileColor : missingTileColor;
                painter.BeginPath();
                AddRect(painter, rect);
                painter.Fill();
            }

            painter.strokeColor = tileBorderColor;
            painter.lineWidth = 1f;
            painter.BeginPath();
            foreach (var tile in summary.Tiles)
            {
                var rect = TileRect(tile);
                if (window.ContainsTile(tile.X, tile.Y) && rect.Overlaps(visible))
                    AddRect(painter, rect);
            }
            painter.Stroke();
        }

        private void DrawSelectedTile(Painter2D painter)
        {
            if (selectedTile != null)
            {
                painter.strokeColor = selectedTileColor;
                painter.lineWidth = 2f;
                painter.BeginPath();
                AddRect(painter, TileRect(selectedTile));
                painter.Stroke();
            }
        }

        private void DrawOutlines(Painter2D painter, Rect visible, TileVisibilityWindow window)
        {
            if (footprints.Count == 0 || metersPerPixel > OutlineMetersPerPixel)
                return;

            // Two passes so trees and other objects can be filled in one path each.
            for (var pass = 0; pass < 2; pass++)
            {
                var trees = pass == 0;
                painter.fillColor = trees ? treeFillColor : outlineFillColor;
                painter.strokeColor = trees ? treeStrokeColor : outlineStrokeColor;
                painter.lineWidth = 1f;
                painter.BeginPath();
                var any = false;
                foreach (var group in ObjectsByTile())
                {
                    if (!MayBeVisible(group, visible, window))
                        continue;
                    for (var index = 0; index < group.Records.Length; index++)
                    {
                        var footprint = group.Footprints[index];
                        if (footprint == null || footprint.IsTree != trees || TexturedView && footprint.HasModel)
                            continue;
                        var item = group.Records[index];
                        var position = DrawnPosition(group.Tile, item);
                        var pixels = footprint.Radius / metersPerPixel;
                        if (pixels < 1.5f ||
                            position.x + footprint.Radius < visible.xMin || position.x - footprint.Radius > visible.xMax ||
                            position.y + footprint.Radius < visible.yMin || position.y - footprint.Radius > visible.yMax)
                            continue;
                        AddFootprint(painter, footprint, position, DrawnHeading(item), pixels < HullPixels);
                        any = true;
                    }
                }
                if (any)
                {
                    if (!TexturedView)
                        painter.Fill();
                    painter.Stroke();
                }
            }
        }

        /// <param name="hullOnly">Draws the convex hull instead of the contours, for objects only a few pixels large.</param>
        private void AddFootprint(Painter2D painter, Footprint footprint, Vector2 position, double headingDegrees, bool hullOnly = false)
        {
            var heading = (float)(headingDegrees * Math.PI / 180.0);
            var sin = Mathf.Sin(heading);
            var cos = Mathf.Cos(heading);
            foreach (var points in hullOnly && footprint.Hull != null ? footprint.HullContours : footprint.Contours)
            {
                painter.MoveTo(MapToScreen(ObjectToMap(points[0], position, sin, cos)));
                for (var index = 1; index < points.Length; index++)
                    painter.LineTo(MapToScreen(ObjectToMap(points[index], position, sin, cos)));
                if (points.Length > 2)
                    painter.ClosePath();
            }
        }

        private void AddRect(Painter2D painter, Rect rect)
        {
            var a = MapToScreen(new Vector2(rect.xMin, rect.yMin));
            var b = MapToScreen(new Vector2(rect.xMax, rect.yMin));
            var c = MapToScreen(new Vector2(rect.xMax, rect.yMax));
            var d = MapToScreen(new Vector2(rect.xMin, rect.yMax));
            painter.MoveTo(a);
            painter.LineTo(b);
            painter.LineTo(c);
            painter.LineTo(d);
            painter.ClosePath();
        }

        /// <summary>
        /// Tells which spline types have no surface from above and are drawn as thin lines: overhead lines dashed, fences
        /// solid. The ground renderer knows them once it has read the spline profiles.
        /// </summary>
        public void SetSplineLineKinds(IReadOnlyDictionary<string, OmsiSplineLineKind> kinds)
        {
            splineLineKinds = kinds ?? new Dictionary<string, OmsiSplineLineKind>();
            foreach (var spline in splines)
            {
                splineLineKinds.TryGetValue(spline.AssetPath ?? string.Empty, out var lineKind);
                spline.LineKind = lineKind;
            }
            MarkDirtyRepaint();
        }

        private void DrawSplines(Painter2D painter, Rect visible, TileVisibilityWindow window)
        {
            DrawLineSplines(painter, visible, window, OmsiSplineLineKind.Fence);
            DrawLineSplines(painter, visible, window, OmsiSplineLineKind.Overhead);
            painter.strokeColor = TexturedView ? quietSplineColor : splineColor;
            painter.lineWidth = TexturedView ? 1.5f : Mathf.Clamp(6f / metersPerPixel, 1.5f, 6f);
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            painter.BeginPath();
            foreach (var spline in QuerySplines(visible, window))
            {
                if (!window.ContainsTile(spline.Tile.X, spline.Tile.Y) || !Touches(spline.Bounds, visible) || spline.LineKind != OmsiSplineLineKind.None)
                    continue;
                var last = MapToScreen(spline.Points[0]);
                painter.MoveTo(last);
                for (var index = 1; index < spline.Points.Length; index++)
                {
                    var point = MapToScreen(spline.Points[index]);
                    // Skip points that would land within two pixels of the previous one; always keep the end.
                    if ((point - last).sqrMagnitude < 4f && index < spline.Points.Length - 1)
                        continue;
                    painter.LineTo(point);
                    last = point;
                }
            }
            painter.Stroke();
        }

        /// <summary>
        /// The lanes of the timetable lines over splines and objects, the highlighted line on top and wider, then the
        /// stops as dots and, close enough, their names.
        /// </summary>
        private void DrawRoutes(MeshGenerationContext context, Painter2D painter, Rect visible)
        {
            if (!showRoutes || routeStops.Count == 0 && routeLanes.Count == 0)
                return;

            var width = Mathf.Clamp(4f / metersPerPixel, 1.5f, 4f);
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            StrokeRouteLanes(painter, visible, false, highlightedLine >= 0 ? quietRouteColor : routeColor, width);
            if (highlightedLine >= 0)
            {
                StrokeRouteLanes(painter, visible, true, stopOutlineColor, width + 3f);
                StrokeRouteLanes(painter, visible, true, routeColor, width + 1f);
            }

            var highlightedStops = highlightedLine >= 0 ? routeLineStops[highlightedLine] : null;
            var radius = metersPerPixel < 2f ? 4f : 3f;
            var labels = new List<RouteStop>();
            painter.lineWidth = 1.5f;
            painter.strokeColor = stopOutlineColor;
            foreach (var stop in routeStops)
            {
                if (!visible.Contains(stop.Position))
                    continue;
                var onLine = highlightedStops != null && highlightedStops.Contains(stop.ObjectId);
                painter.fillColor = highlightedStops == null || onLine ? routeColor : quietRouteColor;
                painter.BeginPath();
                painter.Arc(MapToScreen(stop.Position), onLine ? radius + 1f : radius, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Fill();
                painter.Stroke();
                if (metersPerPixel <= StopLabelMetersPerPixel || onLine && metersPerPixel <= HighlightedStopLabelMetersPerPixel)
                    labels.Add(stop);
            }

            // Names last, so lanes and dots do not cover them; a dark copy behind each keeps it readable on any ground.
            // A name that would overlap one already written is left out, and so is the second stop of a pair with the
            // same name, one for each direction.
            var written = new List<Rect>();
            var writtenNames = new List<KeyValuePair<string, Vector2>>();
            foreach (var stop in labels)
            {
                var screen = MapToScreen(stop.Position);
                var at = screen + new Vector2(radius + 4f, -8f);
                var area = new Rect(at.x, at.y, stop.Name.Length * LabelCharacterPixels, 15f);
                if (written.Exists(other => other.Overlaps(area)) ||
                    writtenNames.Exists(other => other.Key == stop.Name && (other.Value - screen).sqrMagnitude < SameNamePixels * SameNamePixels))
                    continue;
                written.Add(area);
                writtenNames.Add(new KeyValuePair<string, Vector2>(stop.Name, screen));
                context.DrawText(stop.Name, at + new Vector2(1f, 1f), 12f, stopOutlineColor, null);
                context.DrawText(stop.Name, at, 12f, routeColor, null);
            }
        }

        private void DrawSelectedSpline(Painter2D painter)
        {
            if (moreSelectedSplines.Count > 0)
            {
                // All further selected splines go into few strokes, each with one halo, instead of two strokes each.
                painter.strokeColor = selectedObjectColor;
                painter.lineWidth = Mathf.Clamp(6f / metersPerPixel, 1.5f, 6f) + 3f;
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                painter.BeginPath();
                var segments = 0;
                foreach (var more in moreSelectedSplines)
                {
                    if (!splineByRecord.TryGetValue(more, out var line))
                        continue;
                    segments += AddPolyline(painter, line.Points);
                    if (segments >= StrokeSegments)
                    {
                        StrokeHaloed(painter, true);
                        painter.BeginPath();
                        segments = 0;
                    }
                }
                if (segments > 0)
                    StrokeHaloed(painter, true);
            }
            if (selectedSpline == null || !splineByRecord.TryGetValue(selectedSpline, out var path))
                return;
            painter.strokeColor = selectedObjectColor;
            painter.lineWidth = Mathf.Clamp(6f / metersPerPixel, 1.5f, 6f) + 3f;
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            painter.strokeColor = selectedObjectColor;
            painter.lineWidth = Mathf.Clamp(6f / metersPerPixel, 1.5f, 6f) + 3f;
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            if (dragMode != DragMode.SplineEnd)
                StrokePolyline(painter, path.Points, true);
            if (!SplineHandlesShown)
                return;
            // A round handle in the middle bends the spline.
            var middle = MapToScreen(WorldToMap(OmsiSplineEditing.CurvePoint(path.Tile, path.Record, summary.TileSizeMeters)));
            painter.fillColor = handleFillColor;
            painter.strokeColor = selectedObjectColor;
            painter.lineWidth = 2f;
            painter.BeginPath();
            AddCircle(painter, middle, HandleRadius);
            painter.Fill();
            painter.Stroke();
            // Square handles at both ends: drag one to move that end.
            foreach (var end in new[] { path.Points[0], path.Points[path.Points.Length - 1] })
            {
                var screen = MapToScreen(end);
                painter.fillColor = handleFillColor;
                painter.strokeColor = selectedObjectColor;
                painter.lineWidth = 2f;
                painter.BeginPath();
                painter.MoveTo(screen + new Vector2(-HandleRadius, -HandleRadius));
                painter.LineTo(screen + new Vector2(HandleRadius, -HandleRadius));
                painter.LineTo(screen + new Vector2(HandleRadius, HandleRadius));
                painter.LineTo(screen + new Vector2(-HandleRadius, HandleRadius));
                painter.ClosePath();
                painter.Fill();
                painter.Stroke();
            }
        }

        private bool SplineHandlesShown => selectedSpline != null && AllowEditing && AllowSplineEditing && !roadMode && placementAsset == null && !ThreeDimensional;

        /// <summary>The handle of the selected spline under a screen position, or none.</summary>
        private SplineHandleKind? SplineHandleAt(Vector2 screen)
        {
            if (!SplineHandlesShown)
                return null;
            if (!splineByRecord.TryGetValue(selectedSpline, out var path))
                return null;
            if (Vector2.Distance(screen, MapToScreen(path.Points[path.Points.Length - 1])) <= HandleRadius + 3f)
                return SplineHandleKind.End;
            if (Vector2.Distance(screen, MapToScreen(path.Points[0])) <= HandleRadius + 3f)
                return SplineHandleKind.Start;
            var middle = OmsiSplineEditing.CurvePoint(path.Tile, path.Record, summary.TileSizeMeters);
            if (Vector2.Distance(screen, MapToScreen(WorldToMap(middle))) <= HandleRadius + 3f)
                return SplineHandleKind.Curve;
            return null;
        }

        private bool ArmHandlesShown => armHandles.Count > 0 && AllowEditing && AllowSplineEditing && !roadMode && placementAsset == null && !ThreeDimensional;

        /// <summary>Round handles on the arms of the selected junction made here; hidden while one is dragged, as the preview shows the arms.</summary>
        private void DrawArmHandles(Painter2D painter)
        {
            if (!ArmHandlesShown || dragMode == DragMode.JunctionArm || IsDraggingObject())
                return;
            for (var index = 0; index < armHandles.Count; index++)
            {
                painter.fillColor = handleFillColor;
                painter.strokeColor = selectedObjectColor;
                painter.lineWidth = 2f;
                painter.BeginPath();
                var centre = MapToScreen(WorldToMap(armHandles[index]));
                if (index >= armDiamondsFrom)
                {
                    // A diamond reaches further than a circle of the same radius: a little smaller, so both read as the same size.
                    var reach = HandleRadius * 1.15f;
                    painter.MoveTo(new Vector2(centre.x, centre.y - reach));
                    painter.LineTo(new Vector2(centre.x + reach, centre.y));
                    painter.LineTo(new Vector2(centre.x, centre.y + reach));
                    painter.LineTo(new Vector2(centre.x - reach, centre.y));
                    painter.ClosePath();
                }
                else
                    AddCircle(painter, centre, HandleRadius);
                painter.Fill();
                painter.Stroke();
            }
        }

        /// <summary>The arm handle nearest to a screen position within reach, by its place, or -1 (two handles close together: the nearer one).</summary>
        private int ArmHandleAt(Vector2 screen)
        {
            if (!ArmHandlesShown)
                return -1;
            var found = -1;
            var best = HandleRadius + 3f;
            for (var index = 0; index < armHandles.Count; index++)
            {
                var distance = Vector2.Distance(screen, MapToScreen(WorldToMap(armHandles[index])));
                if (distance <= best)
                {
                    best = distance;
                    found = index;
                }
            }
            return found;
        }

        /// <summary>
        /// While building roads: the free spline ends a road can join. Dynamic pointer previews are drawn on
        /// <see cref="roadPreviewOverlay"/> so moving the cursor does not repaint the whole map.
        /// </summary>
        private void DrawRoad(Painter2D painter, Rect? visible, TileVisibilityWindow window)
        {
            if (visible is Rect area && roadMode && ShowSplineEnds && metersPerPixel <= FreeEndMetersPerPixel)
            {
                painter.strokeColor = splineColor;
                painter.lineWidth = 1.5f;
                painter.BeginPath();
                foreach (var spline in QuerySplines(area, window))
                {
                    if (!window.ContainsTile(spline.Tile.X, spline.Tile.Y) || !Touches(spline.Bounds, area) || spline.LineKind != OmsiSplineLineKind.None)
                        continue;
                    if (spline.Record.PreviousId == 0)
                        AddCircle(painter, MapToScreen(spline.Points[0]), 4f);
                    if (spline.Record.NextId == 0)
                        AddCircle(painter, MapToScreen(spline.Points[spline.Points.Length - 1]), 4f);
                }
                painter.Stroke();
            }
        }

        private void DrawRoadPreviewOverlay(MeshGenerationContext context)
        {
            if (summary == null || !hasView || !HasRoadPreviewContent)
                return;
            var painter = context.painter2D;
            if (ThreeDimensional)
            {
                if (ObjectRenderer == null || layout.width < 1f || layout.height < 1f)
                    return;
                DrawRoadPreviewOverlay3D(painter, OrbitCamera());
                return;
            }
            var guides = new List<List<Vector2>>();
            foreach (var line in roadGuides)
                guides.Add(new List<Vector2>(Array.ConvertAll(line, MapToScreen)));
            DrawRoadGuides(painter, guides);
            var anchors = new List<Vector2>();
            foreach (var anchor in markingAnchors)
                anchors.Add(MapToScreen(new Vector2(anchor.x, anchor.z)));
            DrawMarkingAnchors(painter, anchors);
            if (markingSnapTarget.HasValue)
            {
                var snapTarget = markingSnapTarget.Value;
                DrawMarkingSnap(painter, MapToScreen(snapTarget), MapToScreen(snapTarget - markingSnapDirection * (14f * metersPerPixel)),
                    MapToScreen(snapTarget + markingSnapDirection * (14f * metersPerPixel)));
            }

            if (roadPreview.Count > 0)
            {
                painter.strokeColor = handleFillColor;
                painter.lineWidth = 6f;
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                foreach (var piece in roadPreview)
                    StrokePolyline(painter, piece);
                painter.strokeColor = roadPreviewValid ? placementColor : errorColor;
                painter.lineWidth = 3f;
                foreach (var piece in roadPreview)
                    StrokePolyline(painter, piece);
                // Piece boundaries, where each spline of the road begins.
                painter.fillColor = roadPreviewValid ? placementColor : errorColor;
                foreach (var piece in roadPreview)
                {
                    painter.BeginPath();
                    AddCircle(painter, MapToScreen(piece[0]), 2.5f);
                    painter.Fill();
                }
            }
            if (roadAccent.Count > 0)
            {
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                painter.strokeColor = handleFillColor;
                painter.lineWidth = 6f;
                foreach (var piece in roadAccent)
                    StrokePolyline(painter, piece);
                painter.strokeColor = splineColor;
                painter.lineWidth = 3f;
                foreach (var piece in roadAccent)
                    StrokePolyline(painter, piece);
            }
            if (roadStart.HasValue)
            {
                painter.fillColor = placementColor;
                painter.BeginPath();
                AddCircle(painter, MapToScreen(roadStart.Value), 4f);
                painter.Fill();
            }
            foreach (var issue in roadIssues)
            {
                painter.fillColor = issue.Value == OmsiRoadIssueSeverity.Error ? errorColor
                    : issue.Value == OmsiRoadIssueSeverity.Warning ? warningColor : wireColor;
                painter.BeginPath();
                AddCircle(painter, MapToScreen(issue.Key), 5f);
                painter.Fill();
            }
            if (roadSnap.HasValue)
            {
                painter.strokeColor = splineColor;
                painter.lineWidth = 2.5f;
                painter.BeginPath();
                AddCircle(painter, MapToScreen(roadSnap.Value), 9f);
                painter.Stroke();
            }
            if (roadCursor.HasValue)
            {
                var cursorScreen = MapToScreen(roadCursor.Value);
                painter.strokeColor = handleFillColor;
                painter.lineWidth = 3.5f;
                painter.BeginPath();
                AddCircle(painter, cursorScreen, 5f);
                painter.Stroke();
                painter.strokeColor = placementColor;
                painter.lineWidth = 2f;
                painter.BeginPath();
                AddCircle(painter, cursorScreen, 5f);
                painter.Stroke();
            }
        }

        /// <summary>The road tool in 3D: free spline ends. Dynamic previews are drawn on <see cref="roadPreviewOverlay"/>.</summary>
        private void DrawRoad3D(Painter2D painter, MapOrbitCamera camera)
        {
            if (!roadMode)
                return;
            const float lift = 0.3f;
            painter.strokeColor = splineColor;
            painter.lineWidth = 1.5f;
            painter.BeginPath();
            var target = OrbitTarget;
            var reach = OrbitDistance * 3f;
            var window = CurrentVisibilityWindow();
            foreach (var spline in QuerySplines(new Rect(target.x - reach, target.y - reach, reach * 2f, reach * 2f), window))
            {
                if (!window.ContainsTile(spline.Tile.X, spline.Tile.Y) || spline.LineKind != OmsiSplineLineKind.None ||
                    Vector2.Distance(spline.Points[0], target) > reach)
                    continue;
                if (spline.Record.PreviousId == 0 && camera.TryProject(new Vector3(spline.Points[0].x, spline.StartHeight + lift, spline.Points[0].y), out var start))
                    AddCircle(painter, start, 4f);
                var last = spline.Points[spline.Points.Length - 1];
                if (spline.Record.NextId == 0 && camera.TryProject(new Vector3(last.x, spline.EndHeight + lift, last.y), out var end))
                    AddCircle(painter, end, 4f);
            }
            painter.Stroke();
        }

        private void DrawRoadPreviewOverlay3D(Painter2D painter, MapOrbitCamera camera)
        {
            const float lift = 0.3f;
            var guides = new List<List<Vector2>>();
            for (var lineIndex = 0; lineIndex < roadGuides.Count; lineIndex++)
            {
                var line = roadGuides[lineIndex];
                var heights = roadGuideHeights[lineIndex];
                var projected = new List<Vector2>();
                for (var index = 0; index < line.Length; index++)
                    if (camera.TryProject(new Vector3(line[index].x, (heights != null ? heights[index] : GroundAt(line[index])) + lift, line[index].y), out var screen))
                        projected.Add(screen);
                if (projected.Count == line.Length)
                    guides.Add(projected);
            }
            DrawRoadGuides(painter, guides);
            var anchors = new List<Vector2>();
            foreach (var anchor in markingAnchors)
            {
                var ground = new Vector2(anchor.x, anchor.z);
                // Anchors behind the camera keep their place in the list, so the hovered and picked indices still fit.
                anchors.Add(camera.TryProject(new Vector3(anchor.x, (float.IsNaN(anchor.y) ? GroundAt(ground) : anchor.y) + lift, anchor.z), out var screen)
                    ? screen
                    : new Vector2(float.NaN, float.NaN));
            }
            DrawMarkingAnchors(painter, anchors);
            if (markingSnapTarget.HasValue)
            {
                var snapTarget = markingSnapTarget.Value;
                Vector2? Project(Vector2 at) => camera.TryProject(new Vector3(at.x, GroundAt(at) + lift, at.y), out var screen) ? screen : (Vector2?)null;
                var middle = Project(snapTarget);
                var before = Project(snapTarget - markingSnapDirection * 1.5f);
                var after = Project(snapTarget + markingSnapDirection * 1.5f);
                if (middle.HasValue && before.HasValue && after.HasValue)
                    DrawMarkingSnap(painter, middle.Value, before.Value, after.Value);
            }

            for (var pass = 0; pass < 2; pass++)
            {
                painter.strokeColor = pass == 0 ? handleFillColor : roadPreviewValid ? placementColor : errorColor;
                painter.lineWidth = pass == 0 ? 6f : 3f;
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                for (var index = 0; index < roadPreview.Count; index++)
                {
                    var points = roadPreview[index];
                    var heights = roadPreviewHeights[index];
                    var world = new List<Vector3>(points.Length);
                    for (var point = 0; point < points.Length; point++)
                        world.Add(new Vector3(points[point].x, (heights != null ? heights[point] : GroundAt(points[point])) + lift, points[point].y));
                    StrokeWorldLine(painter, camera, world);
                }
            }
            for (var pass = 0; pass < 2 && roadAccent.Count > 0; pass++)
            {
                painter.strokeColor = pass == 0 ? handleFillColor : splineColor;
                painter.lineWidth = pass == 0 ? 6f : 3f;
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                foreach (var points in roadAccent)
                {
                    var world = new List<Vector3>(points.Length);
                    foreach (var point in points)
                        world.Add(new Vector3(point.x, GroundAt(point) + lift, point.y));
                    StrokeWorldLine(painter, camera, world);
                }
            }
            foreach (var issue in roadIssues)
            {
                if (!camera.TryProject(new Vector3(issue.Key.x, GroundAt(issue.Key) + lift, issue.Key.y), out var screen))
                    continue;
                painter.fillColor = issue.Value == OmsiRoadIssueSeverity.Error ? errorColor
                    : issue.Value == OmsiRoadIssueSeverity.Warning ? warningColor : wireColor;
                painter.BeginPath();
                AddCircle(painter, screen, 5f);
                painter.Fill();
            }
            if (roadSnap.HasValue && camera.TryProject(new Vector3(roadSnap.Value.x, GroundAt(roadSnap.Value) + lift, roadSnap.Value.y), out var snap))
            {
                painter.strokeColor = splineColor;
                painter.lineWidth = 2.5f;
                painter.BeginPath();
                AddCircle(painter, snap, 9f);
                painter.Stroke();
            }
            if (roadCursor.HasValue)
            {
                var groundHeight = GroundAt(roadCursor.Value);
                var targetHeight = roadCursorHeight ?? groundHeight;
                var hasGround = camera.TryProject(new Vector3(roadCursor.Value.x, groundHeight + lift, roadCursor.Value.y), out var groundScreen);
                var hasTarget = camera.TryProject(new Vector3(roadCursor.Value.x, targetHeight + lift, roadCursor.Value.y), out var targetScreen);
                if (hasGround && hasTarget && Mathf.Abs(targetHeight - groundHeight) > 0.05f)
                {
                    // Vertical stem from the projected ground point up/down to the target height circle.
                    painter.strokeColor = handleFillColor;
                    painter.lineWidth = 3.5f;
                    painter.lineCap = LineCap.Round;
                    painter.BeginPath();
                    painter.MoveTo(groundScreen);
                    painter.LineTo(targetScreen);
                    painter.Stroke();
                    painter.strokeColor = placementColor;
                    painter.lineWidth = 1.5f;
                    painter.BeginPath();
                    painter.MoveTo(groundScreen);
                    painter.LineTo(targetScreen);
                    painter.Stroke();
                    painter.fillColor = placementColor;
                    painter.BeginPath();
                    AddCircle(painter, groundScreen, 2.5f);
                    painter.Fill();
                }
                if (hasTarget)
                {
                    painter.strokeColor = handleFillColor;
                    painter.lineWidth = 3.5f;
                    painter.BeginPath();
                    AddCircle(painter, targetScreen, 5f);
                    painter.Stroke();
                    painter.strokeColor = placementColor;
                    painter.lineWidth = 2f;
                    painter.BeginPath();
                    AddCircle(painter, targetScreen, 5f);
                    painter.Stroke();
                }
            }
        }

        /// <summary>Connection points of junction objects as diamonds with a stroke the way a road leaves them, coloured by state.</summary>
        private void DrawJunctionMarkers(Painter2D painter, Rect viewport, TileVisibilityWindow window)
        {
            foreach (var marker in junctionMarkers)
            {
                if (!marker.IsSelected && !IsPointInVisibility(marker.Position, window))
                    continue;
                var map = WorldToMap(marker.Position);
                if (!viewport.Contains(map))
                    continue;
                var heading = marker.HeadingDegrees * Mathf.Deg2Rad;
                var ahead = map + new Vector2(Mathf.Sin(heading), Mathf.Cos(heading)) * (14f * metersPerPixel);
                DrawJunctionMarker(painter, MapToScreen(map), MapToScreen(ahead), marker.State);
            }
        }

        private void DrawJunctionMarkers3D(Painter2D painter, MapOrbitCamera camera)
        {
            const float lift = 0.3f;
            var window = CurrentVisibilityWindow();
            foreach (var marker in junctionMarkers)
            {
                if (!marker.IsSelected && !IsPointInVisibility(marker.Position, window))
                    continue;
                var map = WorldToMap(marker.Position);
                var heading = marker.HeadingDegrees * Mathf.Deg2Rad;
                var ahead = map + new Vector2(Mathf.Sin(heading), Mathf.Cos(heading)) * 2f;
                if (camera.TryProject(new Vector3(map.x, marker.Height + lift, map.y), out var screen) &&
                    camera.TryProject(new Vector3(ahead.x, marker.Height + lift, ahead.y), out var tip))
                    DrawJunctionMarker(painter, screen, tip, marker.State);
            }
        }

        private void DrawJunctionMarker(Painter2D painter, Vector2 screen, Vector2 tip, OmsiJunctionPortState state)
        {
            var color = state == OmsiJunctionPortState.Connected ? placementColor
                : state == OmsiJunctionPortState.NeedsReview ? warningColor
                : state == OmsiJunctionPortState.Invalid ? errorColor
                : wireColor;
            painter.strokeColor = color;
            painter.lineWidth = 2f;
            painter.lineCap = LineCap.Round;
            painter.BeginPath();
            painter.MoveTo(screen);
            painter.LineTo(tip);
            painter.Stroke();
            const float size = 6f;
            painter.fillColor = handleFillColor;
            painter.BeginPath();
            painter.MoveTo(screen + new Vector2(0f, -size));
            painter.LineTo(screen + new Vector2(size, 0f));
            painter.LineTo(screen + new Vector2(0f, size));
            painter.LineTo(screen + new Vector2(-size, 0f));
            painter.ClosePath();
            painter.Fill();
            painter.Stroke();
        }

        private float GroundAt(Vector2 map)
        {
            return GroundHeight != null ? GroundHeight(map) : 0f;
        }

        private void StrokePolyline(Painter2D painter, Vector2[] points, bool haloed = false)
        {
            if (points.Length < 2)
                return;
            painter.BeginPath();
            AddPolyline(painter, points);
            StrokeHaloed(painter, haloed);
        }

        /// <summary>Adds a polyline to the current path, leaving out points less than a pixel from the last one; the segments added.</summary>
        private int AddPolyline(Painter2D painter, Vector2[] points)
        {
            if (points.Length < 2)
                return 0;
            var last = MapToScreen(points[0]);
            painter.MoveTo(last);
            var segments = 0;
            for (var index = 1; index < points.Length; index++)
            {
                var point = MapToScreen(points[index]);
                if ((point - last).sqrMagnitude < 1f && index < points.Length - 1)
                    continue;
                painter.LineTo(point);
                last = point;
                segments++;
            }
            return segments;
        }

        private static void AddCircle(Painter2D painter, Vector2 center, float radius)
        {
            painter.MoveTo(center + new Vector2(radius, 0f));
            painter.Arc(center, radius, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
        }

        /// <summary>The spline nearest to a screen position within the pick radius, for clicks where no object is.</summary>
        private bool TryPickSpline(Vector2 screen, out OmsiTileSummary pickedTile, out OmsiSplineRecord pickedSpline)
        {
            CompleteSplineCache();
            pickedTile = null;
            pickedSpline = null;
            var map = ScreenToMap(screen);
            var reach = PickRadius * metersPerPixel;
            var nearest = reach;
            var window = CurrentVisibilityWindow();
            foreach (var spline in QuerySplines(new Rect(map.x - reach, map.y - reach, reach * 2f, reach * 2f), window))
            {
                if (!window.ContainsTile(spline.Tile.X, spline.Tile.Y))
                    continue;
                var bounds = spline.Bounds;
                if (map.x < bounds.xMin - reach || map.x > bounds.xMax + reach || map.y < bounds.yMin - reach || map.y > bounds.yMax + reach)
                    continue;
                for (var index = 1; index < spline.Points.Length; index++)
                {
                    var distance = DistanceToSegment(map, spline.Points[index - 1], spline.Points[index]);
                    if (distance <= nearest)
                    {
                        nearest = distance;
                        pickedTile = spline.Tile;
                        pickedSpline = spline.Record;
                    }
                }
            }
            return pickedSpline != null;
        }

        private static float DistanceToSegment(Vector2 point, Vector2 from, Vector2 to)
        {
            var segment = to - from;
            var lengthSquared = segment.sqrMagnitude;
            var t = lengthSquared < 1e-12f ? 0f : Mathf.Clamp01(Vector2.Dot(point - from, segment) / lengthSquared);
            return Vector2.Distance(point, from + segment * t);
        }

        private void StrokeRouteLanes(Painter2D painter, Rect visible, bool highlighted, Color color, float width)
        {
            painter.strokeColor = color;
            painter.lineWidth = width;
            painter.BeginPath();
            var any = false;
            foreach (var lane in routeLanes)
            {
                if (!lane.Bounds.Overlaps(visible) || highlighted && !lane.Lines.Contains(highlightedLine))
                    continue;
                any = true;
                var last = MapToScreen(lane.Points[0]);
                painter.MoveTo(last);
                for (var index = 1; index < lane.Points.Length; index++)
                {
                    var point = MapToScreen(lane.Points[index]);
                    if ((point - last).sqrMagnitude < 4f && index < lane.Points.Length - 1)
                        continue;
                    painter.LineTo(point);
                    last = point;
                }
            }
            if (any)
                painter.Stroke();
        }

        /// <summary>Adds a screen polyline to the path as dashes, the pattern running on over its points.</summary>
        private static int AddDashedPath(Painter2D painter, IReadOnlyList<Vector2> points, float dash, float gap)
        {
            if (points.Count < 2)
                return 0;
            var last = points[0];
            painter.MoveTo(last);
            var phase = 0f;
            var dashes = 0;
            for (var index = 1; index < points.Count; index++)
            {
                var point = points[index];
                var length = Vector2.Distance(last, point);
                var travelled = 0f;
                while (travelled < length)
                {
                    var inDash = phase < dash;
                    var step = Mathf.Min(length - travelled, inDash ? dash - phase : dash + gap - phase);
                    travelled += step;
                    phase += step;
                    var at = Vector2.Lerp(last, point, travelled / length);
                    if (inDash)
                    {
                        painter.LineTo(at);
                        dashes++;
                    }
                    else
                        painter.MoveTo(at);
                    if (phase >= dash + gap)
                        phase = 0f;
                }
                last = point;
            }
            return dashes;
        }

        /// <summary>
        /// The anchors of the markings tool as small rings, the one under the pointer larger and the one a line starts from
        /// filled in the placement colour.
        /// </summary>
        private void DrawMarkingAnchors(Painter2D painter, List<Vector2> screen)
        {
            if (screen.Count == 0)
                return;
            painter.lineWidth = 1.5f;
            for (var index = 0; index < screen.Count; index++)
            {
                if (float.IsNaN(screen[index].x))
                    continue;
                var picked = index == pickedAnchor;
                var hovered = index == hoveredAnchor;
                var kind = index < markingAnchorKinds.Count ? markingAnchorKinds[index] : MarkingAnchorKind.Anchor;
                if (kind != MarkingAnchorKind.Anchor)
                {
                    // A free marking point: a diamond in the colour of the anchors, full where it snapped, hollow where it was set freely.
                    var size = picked || hovered ? 7f : 5.5f;
                    painter.fillColor = picked ? placementColor : kind == MarkingAnchorKind.SnappedPoint ? splineColor : handleFillColor;
                    painter.strokeColor = picked || hovered ? placementColor : splineColor;
                    painter.lineWidth = 1.5f;
                    painter.BeginPath();
                    painter.MoveTo(screen[index] + new Vector2(0f, -size));
                    painter.LineTo(screen[index] + new Vector2(size, 0f));
                    painter.LineTo(screen[index] + new Vector2(0f, size));
                    painter.LineTo(screen[index] + new Vector2(-size, 0f));
                    painter.ClosePath();
                    painter.Fill();
                    painter.Stroke();
                    continue;
                }
                painter.fillColor = picked ? placementColor : handleFillColor;
                painter.strokeColor = picked || hovered ? placementColor : splineColor;
                painter.BeginPath();
                AddCircle(painter, screen[index], picked || hovered ? 6f : 4f);
                painter.Fill();
                painter.Stroke();
            }
        }

        /// <summary>Where a marking point would snap to: a crosshair with a short guide line along the place it lies on.</summary>
        private void DrawMarkingSnap(Painter2D painter, Vector2 target, Vector2 guideFrom, Vector2 guideTo)
        {
            painter.lineCap = LineCap.Butt;
            // A dark halo under the colour keeps the crosshair legible on the map.
            for (var pass = 0; pass < 2; pass++)
            {
                painter.strokeColor = pass == 0 ? handleFillColor : placementColor;
                painter.lineWidth = pass == 0 ? 4f : 1.5f;
                painter.BeginPath();
                painter.MoveTo(guideFrom);
                painter.LineTo(guideTo);
                painter.MoveTo(target + new Vector2(-9f, 0f));
                painter.LineTo(target + new Vector2(9f, 0f));
                painter.MoveTo(target + new Vector2(0f, -9f));
                painter.LineTo(target + new Vector2(0f, 9f));
                painter.Stroke();
            }
        }

        /// <summary>The road tool's construction lines, dashed, with a dot at each inner point such as a curve's control point.</summary>
        private void DrawRoadGuides(Painter2D painter, List<List<Vector2>> screenLines)
        {
            if (screenLines.Count == 0)
                return;
            painter.strokeColor = splineColor;
            painter.lineWidth = 1.5f;
            painter.lineCap = LineCap.Butt;
            painter.lineJoin = LineJoin.Miter;
            painter.BeginPath();
            foreach (var line in screenLines)
                AddDashedPath(painter, line, 7f, 5f);
            painter.Stroke();
            painter.fillColor = splineColor;
            foreach (var line in roadGuideDots ? screenLines : new List<List<Vector2>>())
                for (var index = 1; index < line.Count - 1; index++)
                {
                    painter.BeginPath();
                    AddCircle(painter, line[index], 4f);
                    painter.Fill();
                }
        }

        /// <summary>Overhead lines as dashes of 6 pixels with gaps of 4, fences as a solid line, both 1 pixel wide.</summary>
        private void DrawLineSplines(Painter2D painter, Rect visible, TileVisibilityWindow window, OmsiSplineLineKind kind)
        {
            const float dash = 6f;
            const float gap = 4f;
            var dashed = kind == OmsiSplineLineKind.Overhead;
            painter.strokeColor = dashed ? wireColor : fenceColor;
            painter.lineWidth = 1f;
            painter.lineCap = LineCap.Butt;
            painter.lineJoin = LineJoin.Miter;
            painter.BeginPath();
            var any = false;
            foreach (var spline in QuerySplines(visible, window))
            {
                if (!window.ContainsTile(spline.Tile.X, spline.Tile.Y) || spline.LineKind != kind || !Touches(spline.Bounds, visible))
                    continue;
                any = true;
                var last = MapToScreen(spline.Points[0]);
                painter.MoveTo(last);
                // Distance into the current dash or gap, so the pattern runs on over the points of the line.
                var phase = 0f;
                for (var index = 1; index < spline.Points.Length; index++)
                {
                    var point = MapToScreen(spline.Points[index]);
                    if (!dashed)
                    {
                        painter.LineTo(point);
                        last = point;
                        continue;
                    }
                    var length = Vector2.Distance(last, point);
                    var travelled = 0f;
                    while (travelled < length)
                    {
                        var inDash = phase < dash;
                        var step = Mathf.Min(length - travelled, inDash ? dash - phase : dash + gap - phase);
                        travelled += step;
                        phase += step;
                        var at = Vector2.Lerp(last, point, travelled / length);
                        if (inDash)
                            painter.LineTo(at);
                        else
                            painter.MoveTo(at);
                        if (phase >= dash + gap)
                            phase = 0f;
                    }
                    last = point;
                }
            }
            if (any)
                painter.Stroke();
        }

        private void DrawObjects(MeshGenerationContext context, Painter2D painter, Rect visible, TileVisibilityWindow window)
        {
            var half = metersPerPixel < 0.2f ? 3f : metersPerPixel < 1f ? 2f : 1.5f;
            var showHeading = metersPerPixel < 0.6f;
            var markers = markerCenters;
            markers.Clear();
            // Far out many markers share a pixel; one each per 2 × 2 pixel cell looks the same and draws much less.
            var cellsAcross = (int)(layout.width / 2f) + 1;
            var cellsDown = (int)(layout.height / 2f) + 1;
            bool[] occupied = null;
            if (metersPerPixel > 2f && cellsAcross > 0 && cellsDown > 0)
            {
                if (occupiedCells.Length < cellsAcross * cellsDown)
                    occupiedCells = new bool[cellsAcross * cellsDown];
                else
                    Array.Clear(occupiedCells, 0, cellsAcross * cellsDown);
                occupied = occupiedCells;
            }
            if (showHeading)
            {
                painter.strokeColor = headingColor;
                painter.lineWidth = 1f;
                painter.BeginPath();
            }

            foreach (var group in ObjectsByTile())
            {
                if (!MayBeVisible(group, visible, window))
                    continue;
                for (var index = 0; index < group.Records.Length; index++)
                {
                    var footprint = group.Footprints[index];
                    if (TexturedView && footprint != null && footprint.HasModel)
                        continue;
                    var item = group.Records[index];
                    var map = DrawnPosition(group.Tile, item);
                    if (!visible.Contains(map))
                        continue;
                    var screen = MapToScreen(map);
                    if (occupied != null)
                    {
                        var cellX = (int)(screen.x / 2f);
                        var cellY = (int)(screen.y / 2f);
                        if (cellX >= 0 && cellY >= 0 && cellX < cellsAcross && cellY < cellsDown)
                        {
                            if (occupied[cellY * cellsAcross + cellX])
                                continue;
                            occupied[cellY * cellsAcross + cellX] = true;
                        }
                    }
                    markers.Add(screen);
                    if (showHeading)
                    {
                        var heading = (float)(DrawnHeading(item) * Math.PI / 180.0);
                        painter.MoveTo(screen);
                        painter.LineTo(screen + new Vector2(Mathf.Sin(heading), -Mathf.Cos(heading)) * 7f);
                    }
                }
            }

            if (showHeading)
                painter.Stroke();
            WriteQuads(context, markers, half, objectColor);
        }

        /// <summary>Square markers written straight into meshes; much cheaper than vector circles for thousands of objects.</summary>
        private static void WriteQuads(MeshGenerationContext context, List<Vector2> centers, float half, Color32 color)
        {
            for (var start = 0; start < centers.Count; start += QuadsPerMesh)
            {
                var count = Math.Min(QuadsPerMesh, centers.Count - start);
                var mesh = context.Allocate(count * 4, count * 6);
                for (var index = 0; index < count; index++)
                {
                    var point = centers[start + index];
                    mesh.SetNextVertex(new Vertex { position = new Vector3(point.x - half, point.y - half, Vertex.nearZ), tint = color });
                    mesh.SetNextVertex(new Vertex { position = new Vector3(point.x + half, point.y - half, Vertex.nearZ), tint = color });
                    mesh.SetNextVertex(new Vertex { position = new Vector3(point.x + half, point.y + half, Vertex.nearZ), tint = color });
                    mesh.SetNextVertex(new Vertex { position = new Vector3(point.x - half, point.y + half, Vertex.nearZ), tint = color });
                    var first = (ushort)(index * 4);
                    mesh.SetNextIndex(first);
                    mesh.SetNextIndex((ushort)(first + 1));
                    mesh.SetNextIndex((ushort)(first + 2));
                    mesh.SetNextIndex(first);
                    mesh.SetNextIndex((ushort)(first + 2));
                    mesh.SetNextIndex((ushort)(first + 3));
                }
            }
        }

        private void DrawSelection(Painter2D painter)
        {
            if (selection.Count == 0)
                return;

            painter.strokeColor = selectedObjectColor;
            painter.lineWidth = 2f;
            painter.BeginPath();
            foreach (var item in selection)
            {
                var position = DrawnPosition(item.Tile, item.Record);
                if (footprints.TryGetValue(item.Record.AssetPath, out var footprint))
                    AddFootprint(painter, footprint, position, DrawnHeading(item.Record));
                var screen = MapToScreen(position);
                painter.MoveTo(screen + new Vector2(7f, 0f));
                painter.Arc(screen, 7f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
            }
            StrokeHaloed(painter, true);
            // A group shows its handle only with the rotate tool: its line points at the turn, not at a heading.
            if (!HasRotationHandle() || (TurnsGroup && !CanRotate))
                return;

            var objectScreen = RotationOriginScreen();
            var handle = HandleScreen(objectScreen);
            painter.BeginPath();
            painter.MoveTo(objectScreen);
            painter.LineTo(handle);
            StrokeHaloed(painter, true);
            if (TurnsGroup)
            {
                painter.fillColor = selectedObjectColor;
                painter.BeginPath();
                painter.Arc(objectScreen, 3f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Fill();
            }

            if (CanRotate)
            {
                painter.fillColor = dragMode == DragMode.Rotate ? selectedObjectColor : handleFillColor;
                painter.BeginPath();
                painter.Arc(handle, HandleRadius, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Fill();
                StrokeHaloed(painter, true);
            }
        }

        /// <summary>Where each object of a group lies when its middle is at a position and the group is turned clockwise by the placement heading.</summary>
        private IEnumerable<KeyValuePair<PlacementGroupItem, Vector2>> GroupPositions(Vector2 middle, out double turn)
        {
            turn = placementHeading;
            var radians = turn * Math.PI / 180.0;
            var sin = Math.Sin(radians);
            var cos = Math.Cos(radians);
            var list = new List<KeyValuePair<PlacementGroupItem, Vector2>>(placementGroup.Count);
            foreach (var item in placementGroup)
                list.Add(new KeyValuePair<PlacementGroupItem, Vector2>(item,
                    middle + new Vector2((float)(item.OffsetX * cos + item.OffsetY * sin), (float)(-item.OffsetX * sin + item.OffsetY * cos))));
            return list;
        }

        private void DrawGroupPlacement(Painter2D painter)
        {
            var middle = PlacementPosition.Value;
            painter.strokeColor = placementColor;
            painter.lineWidth = 2f;
            foreach (var pair in GroupPositions(middle, out var turn))
            {
                if (footprints.TryGetValue(pair.Key.Asset, out var footprint))
                {
                    painter.fillColor = placementFillColor;
                    painter.BeginPath();
                    AddFootprint(painter, footprint, pair.Value, pair.Key.HeadingDegrees + turn);
                    painter.Fill();
                    painter.Stroke();
                }
                else
                {
                    painter.BeginPath();
                    painter.Arc(MapToScreen(pair.Value), 4f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Stroke();
                }
            }
            var screen = MapToScreen(middle);
            painter.BeginPath();
            painter.MoveTo(screen + new Vector2(-6f, 0f));
            painter.LineTo(screen + new Vector2(6f, 0f));
            painter.MoveTo(screen + new Vector2(0f, -6f));
            painter.LineTo(screen + new Vector2(0f, 6f));
            painter.Stroke();
        }

        private void DrawPlacement(Painter2D painter)
        {
            if (placementAsset == null || !PlacementPosition.HasValue)
                return;
            if (placementGroup != null)
            {
                DrawGroupPlacement(painter);
                return;
            }

            var position = PlacementPosition.Value;
            var placementHeading = PlacementPreviewHeading;
            var screen = MapToScreen(position);
            painter.strokeColor = placementColor;
            painter.lineWidth = 2f;
            if (footprints.TryGetValue(placementAsset, out var footprint))
            {
                painter.fillColor = placementFillColor;
                painter.BeginPath();
                AddFootprint(painter, footprint, position, placementHeading);
                painter.Fill();
                painter.Stroke();
            }
            var heading = (float)(placementHeading * Math.PI / 180.0);
            painter.BeginPath();
            painter.Arc(screen, 5f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
            painter.MoveTo(screen);
            painter.LineTo(screen + new Vector2(Mathf.Sin(heading), -Mathf.Cos(heading)) * HandleDistance);
            painter.Stroke();
        }

        private void SetPlacementPointer(Vector2? screen, bool free = false)
        {
            if (placementAsset == null)
                return;
            if (ThreeDimensional)
            {
                var ground = screen.HasValue && hasView && summary != null ? GroundPoint(OrbitCamera().RayThrough(screen.Value)) : null;
                placementPointer = ground.HasValue ? new Vector2(ground.Value.x, ground.Value.z) : (Vector2?)null;
            }
            else
            {
                placementPointer = screen.HasValue ? ScreenToMap(screen.Value) : (Vector2?)null;
            }
            placementSnap = !free && placementGroup == null && placementPointer.HasValue && PlacementSnapper != null
                ? PlacementSnapper(placementPointer.Value.x + originX, placementPointer.Value.y + originY)
                : null;
            NotifyPlacementPreview();
            MarkDirtyRepaint();
        }

        private void DrawBox(Painter2D painter)
        {
            if (dragMode != DragMode.Box)
                return;
            var rect = Rect.MinMaxRect(Mathf.Min(dragStartPointer.x, dragLastPointer.x), Mathf.Min(dragStartPointer.y, dragLastPointer.y),
                Mathf.Max(dragStartPointer.x, dragLastPointer.x), Mathf.Max(dragStartPointer.y, dragLastPointer.y));
            painter.fillColor = boxFillColor;
            painter.strokeColor = selectedObjectColor;
            painter.lineWidth = 1f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.xMin, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMax));
            painter.LineTo(new Vector2(rect.xMin, rect.yMax));
            painter.ClosePath();
            painter.Fill();
            StrokeHaloed(painter, true);
        }

        /// <summary>Where an object is drawn: shifted by the drag while it belongs to the moved selection.</summary>
        private Vector2 DrawnPosition(OmsiTileSummary tile, OmsiObjectRecord item)
        {
            if (IsTurningGroup && selectedRecords.Contains(item))
            {
                GroupTurnOffset(tile, item, groupTurn, out var offsetX, out var offsetY);
                return ToMap(tile, item.LocalX + offsetX, item.LocalY + offsetY);
            }
            return dragMode == DragMode.Move && selectedRecords.Contains(item)
                ? ToMap(tile, item.LocalX + previewLocalX - dragStartLocalX, item.LocalY + previewLocalY - dragStartLocalY)
                : ToMap(tile, item.LocalX, item.LocalY);
        }

        private double DrawnHeading(OmsiObjectRecord item)
        {
            if (IsTurningGroup && selectedRecords.Contains(item))
                return item.HeadingDegrees + groupTurn;
            return dragMode == DragMode.Rotate && ReferenceEquals(item, selectedObject) ? previewHeading : item.HeadingDegrees;
        }

        /// <summary>A single selected object turns about itself; several turn together around their middle.</summary>
        private bool HasRotationHandle()
        {
            return selectedObject != null && (TurnsGroup || selectedTile != null);
        }

        private bool TurnsGroup => selection.Count > 1;

        private bool IsTurningGroup => TurnsGroup && (dragMode == DragMode.Rotate || dragMode == DragMode.Turn);

        /// <summary>The middle of the box around the selected objects' positions in map metres, around which a group turns.</summary>
        private void SelectionMiddle(out double x, out double y)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var item in selection)
            {
                var itemX = item.Tile.X * tileSize + item.Record.LocalX - originX;
                var itemY = item.Tile.Y * tileSize + item.Record.LocalY - originY;
                minX = Math.Min(minX, itemX);
                minY = Math.Min(minY, itemY);
                maxX = Math.Max(maxX, itemX);
                maxY = Math.Max(maxY, itemY);
            }
            x = (minX + maxX) * 0.5;
            y = (minY + maxY) * 0.5;
        }

        /// <summary>The pivot of a group on the map: fixed while it turns, else the middle of the selection.</summary>
        private Vector2 GroupPivot()
        {
            double x = groupPivotX, y = groupPivotY;
            if (!IsTurningGroup)
                SelectionMiddle(out x, out y);
            return new Vector2((float)x, (float)y);
        }

        /// <summary>How far an object of a group moves when the group turns clockwise by an angle around its pivot.</summary>
        private void GroupTurnOffset(OmsiTileSummary tile, OmsiObjectRecord item, double degrees, out double offsetX, out double offsetY)
        {
            var x = tile.X * tileSize + item.LocalX - originX - groupPivotX;
            var y = tile.Y * tileSize + item.LocalY - originY - groupPivotY;
            var radians = degrees * Math.PI / 180.0;
            var sin = Math.Sin(radians);
            var cos = Math.Cos(radians);
            offsetX = x * cos + y * sin - x;
            offsetY = -x * sin + y * cos - y;
        }

        /// <summary>The selected objects turned by <see cref="groupTurn"/> around the pivot, as they would be saved.</summary>
        private List<MapObjectEdit> GroupTurnEdits()
        {
            var edits = new List<MapObjectEdit>(selection.Count);
            foreach (var item in selection)
            {
                GroupTurnOffset(item.Tile, item.Record, groupTurn, out var offsetX, out var offsetY);
                edits.Add(new MapObjectEdit
                {
                    Tile = item.Tile,
                    Record = item.Record,
                    LocalX = item.Record.LocalX + offsetX,
                    LocalY = item.Record.LocalY + offsetY,
                    Height = item.Record.Height,
                    HeadingDegrees = ((item.Record.HeadingDegrees + groupTurn) % 360.0 + 360.0) % 360.0,
                    PitchDegrees = item.Record.PitchDegrees,
                    BankDegrees = item.Record.BankDegrees
                });
            }
            return edits;
        }

        /// <summary>
        /// Turns the selected objects together by an angle, clockwise around the middle of their positions, and saves
        /// it like a finished drag of the rotation handle. False when fewer than two objects are selected.
        /// </summary>
        public bool TurnSelection(double degrees)
        {
            if (!AllowEditing || !TurnsGroup)
                return false;
            SelectionMiddle(out groupPivotX, out groupPivotY);
            groupTurn = degrees;
            ObjectsEdited?.Invoke(GroupTurnEdits());
            groupTurn = 0.0;
            MarkDirtyRepaint();
            return true;
        }

        private Vector2 SelectedObjectScreen()
        {
            return MapToScreen(DrawnPosition(selectedTile, selectedObject));
        }

        /// <summary>Where the rotation handle starts: at the only selected object, or at the pivot of a group.</summary>
        private Vector2 RotationOriginScreen()
        {
            if (!TurnsGroup)
                return SelectedObjectScreen();
            return MapToScreen(GroupPivot());
        }

        /// <summary>The handle of a single object points along its heading; that of a group starts north and shows the turn.</summary>
        private Vector2 HandleScreen(Vector2 originScreen)
        {
            var degrees = !TurnsGroup ? DrawnHeading(selectedObject) : IsTurningGroup ? groupTurn : 0.0;
            var heading = (float)(degrees * Math.PI / 180.0);
            return originScreen + new Vector2(Mathf.Sin(heading), -Mathf.Cos(heading)) * HandleDistance;
        }

        private bool IsDraggingObject()
        {
            return dragMode == DragMode.Move || dragMode == DragMode.Rotate || dragMode == DragMode.Turn;
        }

        /// <summary>The tile of the primary selected object.</summary>
        private OmsiTileSummary PrimaryTile()
        {
            return selection.Count > 0 ? selection[selection.Count - 1].Tile : selectedTile;
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (dragMode == DragMode.JunctionArm && evt.button == 1)
            {
                // A right click during a handle drag cancels it like Esc; no context menu follows (no right-click candidate is noted).
                CancelDrag();
                evt.StopPropagation();
                return;
            }

            if (summary == null || !hasView || dragMode != DragMode.None)
                return;

            Focus();
            var position = (Vector2)evt.localPosition;
            if (ThreeDimensional)
            {
                // Right button turns the camera, the middle one moves it; the left one edits.
                if (evt.button == 1 || evt.button == 2)
                {
                    NoteRightPress(evt.button, position);
                    BeginDrag(evt.button == 1 ? DragMode.Orbit : DragMode.OrbitPan, evt.pointerId, position);
                }
                else if (evt.button == 0 && pickingPoint)
                {
                    var ground = GroundPoint(OrbitCamera().RayThrough(position));
                    if (ground.HasValue)
                        PointPicked?.Invoke(ground.Value.x + originX, ground.Value.z + originY);
                }
                else if (evt.button == 0 && roadMode)
                {
                    var ground = GroundPoint(OrbitCamera().RayThrough(position));
                    if (ground.HasValue)
                    {
                        RoadClickedWithShift?.Invoke(ground.Value.x + originX, ground.Value.z + originY, evt.shiftKey);
                        RoadClicked?.Invoke(ground.Value.x + originX, ground.Value.z + originY);
                    }
                }
                else if (evt.button == 0)
                    PointerDown3D(position, evt.pointerId, evt.ctrlKey || evt.commandKey, evt.shiftKey);
                evt.StopPropagation();
                return;
            }
            if (evt.button == 1 || evt.button == 2)
            {
                NoteRightPress(evt.button, position);
                BeginDrag(DragMode.Pan, evt.pointerId, position);
                evt.StopPropagation();
                return;
            }
            if (evt.button != 0)
                return;

            if (pickingPoint)
            {
                var picked = ScreenToMap(position);
                PointPicked?.Invoke(picked.x + originX, picked.y + originY);
                evt.StopPropagation();
                return;
            }

            if (placementAsset != null)
            {
                RequestPlacement(ScreenToMap(position), evt.shiftKey);
                evt.StopPropagation();
                return;
            }

            if (roadMode)
            {
                // A marking point is pressed rather than clicked: it may be dragged, and a press let go in place is the click.
                var markingPoint = MarkingPointAt(position);
                if (markingPoint >= 0)
                {
                    BeginDrag(DragMode.MarkingPoint, evt.pointerId, position);
                    markingDragMoved = false;
                    MarkingPointDragStarted?.Invoke(markingPoint);
                    evt.StopPropagation();
                    return;
                }
                var world = ScreenToMap(position);
                RoadClickedWithShift?.Invoke(world.x + originX, world.y + originY, evt.shiftKey);
                RoadClicked?.Invoke(world.x + originX, world.y + originY);
                evt.StopPropagation();
                return;
            }

            if (ClickAdder(position))
            {
                evt.StopPropagation();
                return;
            }

            var armHandle = ArmHandleAt(position);
            if (armHandle >= 0)
            {
                BeginDrag(DragMode.JunctionArm, evt.pointerId, position);
                var grabbed = ScreenToMap(position);
                ArmGrabPoint = (grabbed.x + originX, grabbed.y + originY);
                ArmGrabbed = true;
                ArmDragMoved = false;
                ArmDragStarted?.Invoke(armHandle);
                evt.StopPropagation();
                return;
            }

            var splineHandle = SplineHandleAt(position);
            if (splineHandle.HasValue)
            {
                BeginDrag(DragMode.SplineEnd, evt.pointerId, position);
                SplineEndDragStarted?.Invoke(splineHandle.Value);
                evt.StopPropagation();
                return;
            }

            if (!(evt.ctrlKey || evt.commandKey) && ArrowAt(position, out var arrow))
            {
                StartArrowDrag(arrow, evt.pointerId, position);
                evt.StopPropagation();
                return;
            }

            if (CanRotate && HasRotationHandle() &&
                Vector2.Distance(position, HandleScreen(RotationOriginScreen())) <= HandleRadius + 3f)
            {
                if (TurnsGroup)
                    StartGroupTurn(DragMode.Rotate, evt.pointerId, position);
                else
                    StartObjectDrag(DragMode.Rotate, selectedObject, evt.pointerId, position);
                evt.StopPropagation();
                return;
            }

            var toggle = evt.ctrlKey || evt.commandKey;
            if (TryPickObject(position, out var tile, out var item))
            {
                SelectPicked(tile, item, toggle, evt.pointerId, position);
                evt.StopPropagation();
                return;
            }

            if (toggle && TryPickSpline(position, out var toggledTile, out var toggledSpline))
            {
                SplineToggled?.Invoke(toggledTile, toggledSpline);
                evt.StopPropagation();
                return;
            }

            // Shift (alone, or with Ctrl) starts a box that takes only splines, where no object is under the pointer.
            if (toggle || evt.shiftKey)
            {
                boxSplinesOnly = evt.shiftKey;
                BeginDrag(DragMode.Box, evt.pointerId, position);
                evt.StopPropagation();
                return;
            }

            if (TryPickSpline(position, out var splineTile, out var spline))
            {
                SplineClicked?.Invoke(splineTile, spline);
                BeginDrag(DragMode.Pan, evt.pointerId, position);
                evt.StopPropagation();
                return;
            }

            var clickedTile = VisibleTileAt(ScreenToMap(position));
            if (clickedTile != null)
                TileClicked?.Invoke(clickedTile);
            BeginDrag(DragMode.Pan, evt.pointerId, position);
            evt.StopPropagation();
        }

        /// <summary>Reports a placement click at a map position; outside the map the tile is null.</summary>
        private void RequestPlacement(Vector2 map, bool keepPlacing)
        {
            if (placementSnap != null)
                map = PlacementPosition.Value;
            var target = TileAt(map, TileVisibilityWindow.Unlimited);
            var placement = new MapPlacement { Tile = target, KeepPlacing = keepPlacing, Snapped = placementSnap != null };
            if (target != null)
            {
                var rect = TileRect(target);
                // Centimetres are precise enough for a click and keep the written numbers short.
                placement.LocalX = Math.Round(map.x - rect.xMin, 2);
                placement.LocalY = Math.Round(map.y - rect.yMin, 2);
            }
            PlacementRequested?.Invoke(placement);
        }

        /// <summary>
        /// A click on an object: Ctrl adds or removes it, a member of a larger selection keeps the group for dragging,
        /// any other object becomes the selection. With editing allowed, dragging moves the selection.
        /// </summary>
        private void SelectPicked(OmsiTileSummary tile, OmsiObjectRecord item, bool toggle, int pointerId, Vector2 position)
        {
            if (toggle)
            {
                ObjectToggled?.Invoke(tile, item);
            }
            else if (selection.Count > 1 && selectedRecords.Contains(item))
            {
                clickedMember = new MapSelectionItem { Tile = tile, Record = item };
                if (CanMove)
                    StartObjectDrag(DragMode.MovePending, item, pointerId, position);
                else
                    ObjectSelected?.Invoke(tile, item);
            }
            else
            {
                // The shell replaces the selection with this object before the drag starts.
                ObjectSelected?.Invoke(tile, item);
                if (CanMove)
                    StartObjectDrag(DragMode.MovePending, item, pointerId, position);
            }
            MarkDirtyRepaint();
        }

        /// <summary>
        /// A left click in the 3D view, like one from above: in placement mode it places on the ground; on a rotation
        /// ring it starts turning the selected object; on an object, by its model or its marker, it selects it and may
        /// start moving it; Ctrl on empty space starts a selection box; otherwise it selects the tile there.
        /// </summary>
        private void PointerDown3D(Vector2 position, int pointerId, bool toggle, bool keepPlacing)
        {
            var camera = OrbitCamera();
            var ray = camera.RayThrough(position);
            var ground = GroundPoint(ray);
            if (placementAsset != null)
            {
                if (ground.HasValue)
                    RequestPlacement(new Vector2(ground.Value.x, ground.Value.z), keepPlacing);
                return;
            }
            if (!toggle && ClickAdder(position))
                return;

            if (!toggle && RingAt(camera, position, out var ring, out var ringPoint))
            {
                StartTurn(ring, ringPoint, pointerId, position);
                return;
            }
            if (!toggle && ArrowAt(position, out var arrow))
            {
                StartArrowDrag(arrow, pointerId, position);
                return;
            }

            if (TryPick3D(camera, position, out var tile, out var item, out var grabPoint))
            {
                moveGrabPoint = grabPoint;
                SelectPicked(tile, item, toggle, pointerId, position);
                return;
            }

            // Shift on empty space or a road starts a box that takes only splines (as from above).
            if (keepPlacing && !toggle)
            {
                boxSplinesOnly = true;
                BeginDrag(DragMode.Box, pointerId, position);
                return;
            }

            // As from above, a spline is taken where no object is: Ctrl adds or removes it, else it becomes the selection.
            if (TryPickSpline3D(camera, ray, ground, out var splineTile, out var spline, out _))
            {
                if (toggle)
                    SplineToggled?.Invoke(splineTile, spline);
                else
                    SplineClicked?.Invoke(splineTile, spline);
                return;
            }

            if (toggle)
            {
                boxSplinesOnly = keepPlacing;
                BeginDrag(DragMode.Box, pointerId, position);
                return;
            }
            var clickedTile = ground.HasValue ? VisibleTileAt(new Vector2(ground.Value.x, ground.Value.z)) : null;
            if (clickedTile != null)
                TileClicked?.Invoke(clickedTile);
        }

        /// <summary>Objects without a model show a marker in 3D up to this distance from the camera.</summary>
        private const float MarkerReach = 400f;

        /// <summary>
        /// The object under an element position in 3D: the nearest model along the ray, or a marker of an object
        /// without model within <see cref="PickRadius"/> pixels when it lies in front of that model.
        /// </summary>
        private bool TryPick3D(MapOrbitCamera camera, Vector2 position, out OmsiTileSummary tile, out OmsiObjectRecord item,
            out Vector3 grabPoint)
        {
            var started = PerformanceProfiler.Active.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            tile = null;
            item = null;
            grabPoint = default;
            var ray = camera.RayThrough(position);
            var modelDistance = float.MaxValue;
            if (ObjectRenderer != null && ObjectRenderer.TryPick(ray, CurrentVisibilityWindow(), out tile, out item, out modelDistance))
                grabPoint = ray.GetPoint(modelDistance);

            var nearest = PickRadius;
            foreach (var marker in Markers(camera))
            {
                var distance = Vector2.Distance(marker.Screen, position);
                var depth = Vector3.Distance(camera.Position, marker.World);
                if (distance > nearest || depth > modelDistance)
                    continue;
                nearest = distance;
                tile = marker.Tile;
                item = marker.Record;
                grabPoint = marker.World;
            }
            if (started != 0)
                PerformanceProfiler.Active.RecordEvent(
                    "Pick3D",
                    (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                    item != null ? "object" : "miss");
            return item != null;
        }

        /// <summary>The spline pick of the 3D view counts a hit this far beyond the edge of the cross-section, plus the pick radius in pixels, halved.</summary>
        private const float SplinePickMarginMeters = 0.3f;

        /// <summary>
        /// The spline under an element position in 3D, for clicks where no object is: the ray from the camera against the surface of each
        /// spline (cross-section from its profile, height along the spline), the nearest first. <paramref name="ground"/> is where the
        /// ray meets the terrain; surfaces further than that, in tunnels, are not taken. Null spline when none (ADR 098, M5).
        /// </summary>
        private bool TryPickSpline3D(MapOrbitCamera camera, Ray ray, Vector3? ground, out OmsiTileSummary pickedTile,
            out OmsiSplineRecord pickedSpline, out Vector3 point)
        {
            pickedTile = null;
            pickedSpline = null;
            point = default;
            if (splineExtent == null || summary == null)
                return false;
            var maxDistance = ground.HasValue ? Vector3.Distance(ray.origin, ground.Value) + 2f : 4000f;
            var origin = ray.origin;
            var direction = ray.direction;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var margin = SplinePickMarginMeters + PickRadius * 0.5f / camera.PixelsPerMeter(1f) * maxDistance;
            var ribbons = RaySplineRibbons(ray, maxDistance, margin, CurrentVisibilityWindow());
            watch.Restart();
            var hit = OmsiSplineRayPicker.Pick(ribbons,
                origin.x, origin.y, origin.z, direction.x, direction.y, direction.z, maxDistance,
                SplinePickMarginMeters, PickRadius * 0.5f / camera.PixelsPerMeter(1f), out var distance);
            LastSplinePickMilliseconds = watch.Elapsed.TotalMilliseconds;
            if (!(hit?.Owner is SplinePath path))
                return false;
            pickedTile = path.Tile;
            pickedSpline = path.Record;
            point = ray.GetPoint((float)distance);
            return true;
        }

        /// <summary>Milliseconds the last pointer ray took to find the ground, and the last object pick in 3D (diagnostics for the player log).</summary>
        public double LastGroundMilliseconds { get; private set; }

        public double LastObjectPickMilliseconds { get; private set; }

        /// <summary>Milliseconds the last right-click took to find what is under the pointer, in total.</summary>
        public double LastHitMilliseconds { get; private set; }

        /// <summary>Milliseconds the last spline pick in 3D took, without building the ribbons (diagnostics for the player log).</summary>
        public double LastSplinePickMilliseconds { get; private set; }

        /// <summary>Milliseconds the last build of the ribbons took, once after the splines changed (diagnostics).</summary>
        public double LastRibbonBuildMilliseconds { get; private set; }

        private List<OmsiSplineRibbon> RaySplineRibbons(Ray ray, float distance, float margin, TileVisibilityWindow window)
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasSplineRibbons))
            {
                CompleteSplineCache();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                visibleSplineRibbons.Clear();
                var version = ++splineQueryVersion;
                var end = ray.GetPoint(distance);
                // Test bucket bounds before reading profiles or allocating ribbon arrays.
                foreach (var pair in splineBuckets)
                {
                    var rect = new Rect((float)(pair.Key.X * tileSize - originX), (float)(pair.Key.Y * tileSize - originY), (float)tileSize, (float)tileSize);
                    var reach = margin + maximumSplineReach;
                    if (!OmsiSplineRayPicker.SegmentTouchesRectangle(rect.xMin - reach, rect.yMin - reach, rect.xMax + reach, rect.yMax + reach,
                        ray.origin.x, ray.origin.z, end.x, end.z))
                        continue;
                    foreach (var path in pair.Value.Paths)
                    {
                        if (path.QueryVersion == version || !window.ContainsTile(path.Tile.X, path.Tile.Y))
                            continue;
                        path.QueryVersion = version;
                        AddSplineRibbon(path, visibleSplineRibbons);
                    }
                }
                LastRibbonBuildMilliseconds = watch.Elapsed.TotalMilliseconds;
                return visibleSplineRibbons;
            }
        }

        private void AddSplineRibbon(SplinePath path, List<OmsiSplineRibbon> target)
        {
            if (!path.RibbonBuilt)
            {
                path.RibbonBuilt = true;
                path.Ribbon = null;
                var extent = splineExtents[path.AssetPath ?? string.Empty];
                if (extent.HasValue)
                {
                    var x = new double[path.Points.Length];
                    var y = new double[path.Points.Length];
                    var heights = new double[path.Points.Length];
                    for (var index = 0; index < x.Length; index++)
                    {
                        x[index] = path.Points[index].x;
                        y[index] = path.Points[index].y;
                        heights[index] = path.Heights[index];
                    }
                    // A mirrored spline shows its cross-section turned over.
                    var mirrored = path.Record.IsMirrored;
                    path.Ribbon = new OmsiSplineRibbon(path, x, y, heights, mirrored ? -extent.Value.y : extent.Value.x,
                        mirrored ? -extent.Value.x : extent.Value.y, extent.Value.z);
                }
            }
            if (path.Ribbon != null)
                target.Add(path.Ribbon);
        }

        /// <summary>The ground height under a world position of the map (0 without a ground).</summary>
        public float GroundAtWorld(OmsiMapPoint world)
        {
            return GroundAt(WorldToMap(world));
        }

        /// <summary>What lies under a panel position, as a right-click there would find it (for the command line and timing).</summary>
        internal MapContextHit ContextHitAtPanel(Vector2 panelPosition)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var hit = HitAt(this.WorldToLocal(panelPosition));
            LastHitMilliseconds = watch.Elapsed.TotalMilliseconds;
            return hit;
        }

        /// <summary>Where a point of the map lies on the screen in 3D, in panel coordinates, at the given absolute height; false in the view from above or behind the camera.</summary>
        public bool TryScreenPosition3D(OmsiTileSummary tile, double localX, double localY, double height, out Vector2 screen)
        {
            screen = default;
            if (summary == null || !hasView || !ThreeDimensional || tile == null || !OrbitCamera().TryProject(
                    new Vector3(ToMap(tile, localX, localY).x, (float)height, ToMap(tile, localX, localY).y), out var local))
                return false;
            screen = this.LocalToWorld(local);
            return true;
        }

        private struct Marker
        {
            public OmsiTileSummary Tile;
            public OmsiObjectRecord Record;
            public Vector3 World;
            public Vector2 Screen;
        }

        /// <summary>
        /// Objects without a model that the 3D view shows as markers: on the ground under their position plus their
        /// height, within <see cref="MarkerReach"/> of the camera and in front of it.
        /// </summary>
        private IEnumerable<Marker> Markers(MapOrbitCamera camera)
        {
            if (summary == null || hasModel == null)
                yield break;
            var window = CurrentVisibilityWindow();
            var eye = new Vector2(camera.Position.x, camera.Position.z);
            foreach (var group in ObjectsByTile())
            {
                if (!window.ContainsTile(group.Tile.X, group.Tile.Y))
                    continue;
                var closest = new Vector2(Mathf.Clamp(eye.x, group.Bounds.xMin, group.Bounds.xMax), Mathf.Clamp(eye.y, group.Bounds.yMin, group.Bounds.yMax));
                if ((closest - eye).sqrMagnitude > MarkerReach * MarkerReach && dragMode != DragMode.Move)
                    continue;
                foreach (var item in group.ModelLess)
                    if (TryGetMarker(camera, group.Tile, item, out var marker))
                        yield return marker;
            }
        }

        private bool TryGetMarker(MapOrbitCamera camera, OmsiTileSummary tile, OmsiObjectRecord item, out Marker marker)
        {
            marker = default;
            var eye = new Vector2(camera.Position.x, camera.Position.z);
            var map = ToMap(tile, item.LocalX, item.LocalY);
            if ((map - eye).sqrMagnitude > MarkerReach * MarkerReach || hasModel(item.AssetPath))
                return false;
            var world = WorldPosition(tile, item);
            if (!camera.TryProject(world, out var screen))
                return false;
            marker = new Marker { Tile = tile, Record = item, World = world, Screen = screen };
            return true;
        }

        /// <summary>
        /// Where an object stands in 3D: its drawn frame when it has a model, else its marker position on the ground.
        /// </summary>
        private Vector3 WorldPosition(OmsiTileSummary tile, OmsiObjectRecord item)
        {
            if (ObjectRenderer != null && ObjectRenderer.TryGetPlacement(item, out var frame, out _))
                return frame.GetColumn(3);
            // A marker follows a move preview like a model does.
            var moving = dragMode == DragMode.Move && selectedRecords.Contains(item);
            var map = ToMap(tile, item.LocalX + (moving ? previewLocalX - dragStartLocalX : 0.0),
                item.LocalY + (moving ? previewLocalY - dragStartLocalY : 0.0));
            var height = item.Height + (moving ? previewHeightOffset : 0.0);
            return new Vector3(map.x, (GroundHeight != null ? GroundHeight(map) : 0f) + (float)height, map.y);
        }

        /// <summary>Objects whose position appears inside the box between two element positions in 3D.</summary>
        private List<MapSelectionItem> ObjectsInBox3D(Vector2 first, Vector2 second)
        {
            var box = Rect.MinMaxRect(Mathf.Min(first.x, second.x), Mathf.Min(first.y, second.y), Mathf.Max(first.x, second.x),
                Mathf.Max(first.y, second.y));
            var camera = OrbitCamera();
            var result = new List<MapSelectionItem>();
            var window = CurrentVisibilityWindow();
            foreach (var tile in summary.Tiles)
            {
                if (!window.ContainsTile(tile.X, tile.Y))
                    continue;
                foreach (var item in tile.Objects)
                    if (camera.TryProject(WorldPosition(tile, item), out var screen) && box.Contains(screen))
                        result.Add(new MapSelectionItem { Tile = tile, Record = item });
            }
            return result;
        }

        /// <summary>The 3D camera as the ground renderer places it, looking at <see cref="OrbitTarget"/> at <see cref="OrbitHeight"/>.</summary>
        private MapOrbitCamera OrbitCamera()
        {
            return new MapOrbitCamera(new Vector3(OrbitTarget.x, OrbitHeight, OrbitTarget.y), OrbitYaw, OrbitPitch, OrbitDistance, layout.size);
        }

        /// <summary>Where a ray meets the ground, found by stepping between ground heights; null when it points upwards.</summary>
        private Vector3? GroundPoint(Ray ray)
        {
            var height = GroundHeight != null ? GroundHeight(OrbitTarget) : 0f;
            Vector3 point = default;
            for (var step = 0; step < 4; step++)
            {
                if (!TryIntersectHorizontal(ray, height, out point))
                    return null;
                if (GroundHeight == null)
                    break;
                height = GroundHeight(new Vector2(point.x, point.z));
            }
            return point;
        }

        /// <summary>Where a ray meets the horizontal plane at a height, in front of the camera and within reach.</summary>
        private static bool TryIntersectHorizontal(Ray ray, float height, out Vector3 point)
        {
            point = default;
            if (Mathf.Abs(ray.direction.y) < 1e-4f)
                return false;
            var distance = (height - ray.origin.y) / ray.direction.y;
            if (distance <= 0f || distance > 20000f)
                return false;
            point = ray.GetPoint(distance);
            return true;
        }

        /// <summary>
        /// The heading the horizontal arrows follow: that of the selected object when the arrows are local, frozen for
        /// the length of a drag so the axis does not turn under the pointer; otherwise 0, the tile axes.
        /// </summary>
        private double ArrowHeading()
        {
            if (!localArrowAxes || selectedObject == null)
                return 0.0;
            return activeArrow != MoveAxis.None ? arrowHeadingDegrees : DrawnHeading(selectedObject);
        }

        /// <summary>The east and north share of the direction an arrow moves along: object right and forward when local.</summary>
        private Vector2 ArrowEastNorth(MoveAxis axis)
        {
            var heading = (float)(ArrowHeading() * Math.PI / 180.0);
            switch (axis)
            {
                case MoveAxis.East:
                    return new Vector2(Mathf.Cos(heading), -Mathf.Sin(heading));
                case MoveAxis.North:
                    return new Vector2(Mathf.Sin(heading), Mathf.Cos(heading));
                default:
                    return Vector2.zero;
            }
        }

        private Vector3 ArrowDirection(MoveAxis axis)
        {
            if (axis == MoveAxis.Up)
                return Vector3.up;
            var eastNorth = ArrowEastNorth(axis);
            return new Vector3(eastNorth.x, 0f, eastNorth.y);
        }

        private static Color ArrowColor(MoveAxis axis)
        {
            // The colours of the rings: red east like the pitch axis, blue north like bank, green up like heading.
            return axis == MoveAxis.East ? PitchRingColor : axis == MoveAxis.North ? BankRingColor : HeadingRingColor;
        }

        private string ArrowName(MoveAxis axis)
        {
            if (axis == MoveAxis.Up)
                return Loc.T("canvas.arrow.height");
            if (localArrowAxes)
                return Loc.T(axis == MoveAxis.East ? "canvas.arrow.side" : "canvas.arrow.forward"); // i18n:keys
            return axis == MoveAxis.East ? "X" : "Y";
        }

        /// <summary>
        /// The move tool's arrows on screen, from the primary selected object as it is drawn now: east and north from
        /// above, and up in 3D. Each runs from <paramref name="origin"/> to its tip.
        /// </summary>
        private List<KeyValuePair<MoveAxis, Vector2>> Arrows(out Vector2 origin)
        {
            var arrows = new List<KeyValuePair<MoveAxis, Vector2>>(3);
            origin = default;
            if (!HasArrows || summary == null || !hasView)
                return arrows;
            if (!ThreeDimensional)
            {
                origin = MapToScreen(DrawnPosition(PrimaryTile(), selectedObject));
                // Screen y runs down while north runs up.
                var east = ArrowEastNorth(MoveAxis.East);
                var north = ArrowEastNorth(MoveAxis.North);
                arrows.Add(new KeyValuePair<MoveAxis, Vector2>(MoveAxis.East, origin + new Vector2(east.x, -east.y) * ArrowPixels));
                arrows.Add(new KeyValuePair<MoveAxis, Vector2>(MoveAxis.North, origin + new Vector2(north.x, -north.y) * ArrowPixels));
                return arrows;
            }

            var camera = OrbitCamera();
            var world = WorldPosition(PrimaryTile(), selectedObject);
            var depth = camera.Depth(world);
            if (depth <= 1f || !camera.TryProject(world, out origin))
                return arrows;
            var length = ArrowPixels / camera.PixelsPerMeter(depth);
            foreach (var axis in new[] { MoveAxis.East, MoveAxis.North, MoveAxis.Up })
                if (camera.TryProject(world + ArrowDirection(axis) * length, out var tip))
                    arrows.Add(new KeyValuePair<MoveAxis, Vector2>(axis, tip));
            return arrows;
        }

        /// <summary>The arrow whose shaft or head lies within reach of an element position.</summary>
        private bool ArrowAt(Vector2 position, out MoveAxis axis)
        {
            axis = MoveAxis.None;
            var nearest = RingPickDistance;
            foreach (var arrow in Arrows(out var origin))
            {
                // The first part of the shaft stays free, so a click on the object itself does not grab an arrow.
                var start = Vector2.Lerp(origin, arrow.Value, 0.2f);
                var segment = arrow.Value - start;
                var along = segment.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(position - start, segment) / segment.sqrMagnitude) : 0f;
                var distance = Vector2.Distance(start + segment * along, position);
                if (distance >= nearest)
                    continue;
                nearest = distance;
                axis = arrow.Key;
            }
            return axis != MoveAxis.None;
        }

        private void StartArrowDrag(MoveAxis axis, int pointerId, Vector2 position)
        {
            StartObjectDrag(DragMode.Move, selectedObject, pointerId, position);
            // Freeze the heading before the arrow becomes active: ArrowHeading reads the live one until then.
            arrowHeadingDegrees = ArrowHeading();
            activeArrow = axis;
            if (ThreeDimensional)
            {
                arrowOrigin = WorldPosition(PrimaryTile(), selectedObject);
                TryAxisParameter(OrbitCamera().RayThrough(position), out arrowStartParameter);
            }
            ShowDragLabel(position, ArrowName(axis) + " +0.00 m");
        }

        /// <summary>Where along the dragged arrow's axis a pointer ray passes closest, in metres from the arrow's origin.</summary>
        private bool TryAxisParameter(Ray ray, out float parameter)
        {
            parameter = 0f;
            var direction = ArrowDirection(activeArrow);
            var b = Vector3.Dot(direction, ray.direction);
            var denominator = 1f - b * b;
            // Looking along the axis, the pointer cannot say how far to go.
            if (denominator < 1e-3f)
                return false;
            var offset = arrowOrigin - ray.origin;
            parameter = (b * Vector3.Dot(ray.direction, offset) - Vector3.Dot(direction, offset)) / denominator;
            return true;
        }

        /// <summary>
        /// Follows the pointer along the dragged arrow: from above by the pointer's travel along the arrow, in 3D by the
        /// point of the axis nearest to the pointer's ray. Shift moves in whole metres.
        /// </summary>
        private void UpdateArrowMove(Vector2 position, bool snap)
        {
            double offset;
            if (ThreeDimensional)
            {
                if (!TryAxisParameter(OrbitCamera().RayThrough(position), out var parameter))
                    return;
                offset = parameter - arrowStartParameter;
            }
            else
            {
                var eastNorth = ArrowEastNorth(activeArrow);
                // Screen y runs down while north runs up.
                var direction = new Vector2(eastNorth.x, -eastNorth.y);
                offset = Vector2.Dot(position - dragStartPointer, direction) * metersPerPixel;
            }
            if (snap)
                offset = Math.Round(offset);
            var along = ArrowEastNorth(activeArrow);
            previewLocalX = dragStartLocalX + offset * along.x;
            previewLocalY = dragStartLocalY + offset * along.y;
            previewHeightOffset = activeArrow == MoveAxis.Up ? offset : 0.0;
            ShowDragLabel(position, ArrowName(activeArrow) + " " + offset.ToString("+0.00;-0.00") + " m");
        }

        /// <summary>The move tool's arrows, the dragged one bright and the others faint while it is dragged.</summary>
        private void DrawArrows(Painter2D painter)
        {
            var arrows = Arrows(out var origin);
            var dragging = activeArrow != MoveAxis.None;
            foreach (var arrow in arrows)
            {
                var emphasised = dragging ? arrow.Key == activeArrow : arrow.Key == hoveredArrow;
                var colour = ArrowColor(arrow.Key);
                if (dragging && !emphasised)
                    colour.a = 0.35f;
                var tip = arrow.Value;
                var direction = (tip - origin).normalized;
                if (direction == Vector2.zero)
                    continue;
                var side = new Vector2(-direction.y, direction.x) * (ArrowHeadPixels * 0.5f);
                var neck = tip - direction * ArrowHeadPixels;
                painter.strokeColor = colour;
                painter.fillColor = colour;
                painter.lineWidth = emphasised ? 4f : 2.5f;
                painter.BeginPath();
                painter.MoveTo(origin);
                painter.LineTo(neck);
                painter.Stroke();
                painter.BeginPath();
                painter.MoveTo(tip);
                painter.LineTo(neck + side);
                painter.LineTo(neck - side);
                painter.ClosePath();
                painter.Fill();
            }
        }

        /// <summary>
        /// Centre and radius of the rotation rings: at the pivot of the only selected object, around its model and at
        /// least <see cref="MinimumRingPixels"/> across on screen; for several objects around their middle, taking them
        /// all in. False when there are no rings to show.
        /// </summary>
        private bool TryGetRings(MapOrbitCamera camera, out Vector3 centre, out float radius)
        {
            centre = default;
            radius = 0f;
            if (!CanRotate || selectedObject == null || ObjectRenderer == null || dragMode == DragMode.Move)
                return false;
            float reach;
            if (TurnsGroup)
            {
                var pivot = GroupPivot();
                var height = 0f;
                reach = 0f;
                foreach (var item in selection)
                {
                    var position = DrawnPosition(item.Tile, item.Record);
                    var extent = 1f;
                    if (ObjectRenderer.TryGetPlacement(item.Record, out var itemFrame, out var itemBounds))
                    {
                        height += itemFrame.GetColumn(3).y;
                        extent = Mathf.Max(Mathf.Abs(itemBounds.min.x), Mathf.Abs(itemBounds.max.x), Mathf.Abs(itemBounds.min.z), Mathf.Abs(itemBounds.max.z));
                    }
                    else
                    {
                        height += OnGround(position, 0f).y;
                    }
                    reach = Mathf.Max(reach, Vector2.Distance(position, pivot) + extent);
                }
                centre = new Vector3(pivot.x, height / selection.Count, pivot.y);
            }
            else
            {
                if (!ObjectRenderer.TryGetPlacement(selectedObject, out var frame, out var bounds))
                    return false;
                centre = frame.GetColumn(3);
                reach = Mathf.Max(Mathf.Abs(bounds.min.x), Mathf.Abs(bounds.max.x), Mathf.Abs(bounds.min.z), Mathf.Abs(bounds.max.z)) * 1.15f;
            }
            var depth = camera.Depth(centre);
            if (depth <= 1f)
                return false;
            radius = Mathf.Max(reach, MinimumRingPixels / camera.PixelsPerMeter(depth));
            return true;
        }

        /// <summary>
        /// All three rings; objects that join splines, like crossings, keep pitch and bank and get only heading, and so
        /// does a group, which turns about the vertical through its middle.
        /// </summary>
        private IEnumerable<RingAxis> VisibleRings()
        {
            yield return RingAxis.Heading;
            if (!TurnsGroup && !ObjectRenderer.HasSplineHelper(selectedObject.AssetPath))
            {
                yield return RingAxis.Pitch;
                yield return RingAxis.Bank;
            }
        }

        /// <summary>The selected object's orientation, as previewed while a ring is dragged; for a group the turn so far.</summary>
        private void CurrentOrientation(out double heading, out double pitch, out double bank)
        {
            if (TurnsGroup)
            {
                heading = IsTurningGroup ? groupTurn : 0.0;
                pitch = 0.0;
                bank = 0.0;
                return;
            }
            var turning = dragMode == DragMode.Turn;
            heading = turning ? previewHeading : selectedObject.HeadingDegrees;
            pitch = turning ? previewPitch : selectedObject.PitchDegrees;
            bank = turning ? previewBank : selectedObject.BankDegrees;
        }

        /// <summary>
        /// The axis a ring turns about, in the order OMSI applies the angles: heading about the vertical, pitch about
        /// the right axis after heading, bank about the forward axis after heading and pitch.
        /// </summary>
        private static Vector3 RingNormal(RingAxis ring, double heading, double pitch)
        {
            switch (ring)
            {
                case RingAxis.Pitch:
                    return Quaternion.Euler(0f, (float)heading, 0f) * Vector3.right;
                case RingAxis.Bank:
                    return Quaternion.Euler((float)pitch, (float)heading, 0f) * Vector3.forward;
                default:
                    return Vector3.up;
            }
        }

        private static Vector3[] RingPoints(Vector3 centre, Vector3 normal, float radius)
        {
            var u = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.forward).normalized;
            var v = Vector3.Cross(normal, u);
            var points = new Vector3[RingSegments + 1];
            for (var index = 0; index <= RingSegments; index++)
            {
                var angle = 2f * Mathf.PI * index / RingSegments;
                points[index] = centre + (u * Mathf.Cos(angle) + v * Mathf.Sin(angle)) * radius;
            }
            return points;
        }

        /// <summary>The ring nearest to an element position within reach, and the point on it under the pointer.</summary>
        private bool RingAt(MapOrbitCamera camera, Vector2 position, out RingAxis ring, out Vector3 point)
        {
            ring = RingAxis.None;
            point = default;
            if (!TryGetRings(camera, out var centre, out var radius))
                return false;
            CurrentOrientation(out var heading, out var pitch, out _);
            var nearest = RingPickDistance;
            foreach (var axis in VisibleRings())
            {
                var points = RingPoints(centre, RingNormal(axis, heading, pitch), radius);
                for (var index = 0; index < RingSegments; index++)
                {
                    if (!camera.TryProject(points[index], out var a) || !camera.TryProject(points[index + 1], out var b))
                        continue;
                    var segment = b - a;
                    var along = segment.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(position - a, segment) / segment.sqrMagnitude) : 0f;
                    var distance = Vector2.Distance(a + segment * along, position);
                    if (distance >= nearest)
                        continue;
                    nearest = distance;
                    ring = axis;
                    point = Vector3.Lerp(points[index], points[index + 1], along);
                }
            }
            return ring != RingAxis.None;
        }

        private void StartTurn(RingAxis ring, Vector3 ringPoint, int pointerId, Vector2 position)
        {
            if (TurnsGroup)
            {
                TryGetRings(OrbitCamera(), out turnCentre, out _);
                activeRing = RingAxis.Heading;
                turnAxis = Vector3.up;
                turnLastVector = Vector3.ProjectOnPlane(ringPoint - turnCentre, turnAxis);
                turnStartAngle = 0.0;
                turnAngle = 0.0;
                StartGroupTurn(DragMode.Turn, pointerId, position);
                ShowAngle(position);
                return;
            }
            ObjectRenderer.TryGetPlacement(selectedObject, out var frame, out _);
            previewHeading = selectedObject.HeadingDegrees;
            previewPitch = selectedObject.PitchDegrees;
            previewBank = selectedObject.BankDegrees;
            activeRing = ring;
            turnCentre = frame.GetColumn(3);
            turnAxis = RingNormal(ring, previewHeading, previewPitch);
            turnLastVector = Vector3.ProjectOnPlane(ringPoint - turnCentre, turnAxis);
            turnStartAngle = ring == RingAxis.Pitch ? previewPitch : ring == RingAxis.Bank ? previewBank : previewHeading;
            turnAngle = turnStartAngle;
            BeginDrag(DragMode.Turn, pointerId, position);
            ShowAngle(position);
        }

        /// <summary>
        /// Follows the pointer around the ring: where its ray meets the ring's plane, the angle from the last such point
        /// adds to the turn. Shift rounds the angle to 15° steps.
        /// </summary>
        private void UpdateTurn(Vector2 position, bool snap)
        {
            var ray = OrbitCamera().RayThrough(position);
            // Seen edge-on, the plane gives no useful point; the turn waits until the view or pointer allows it.
            if (Mathf.Abs(Vector3.Dot(ray.direction, turnAxis)) < 0.02f || !new Plane(turnAxis, turnCentre).Raycast(ray, out var enter) ||
                enter > 20000f)
                return;
            var current = ray.GetPoint(enter) - turnCentre;
            if (current.sqrMagnitude < 1e-6f)
                return;
            turnAngle += Vector3.SignedAngle(turnLastVector, current, turnAxis);
            turnLastVector = current;
            var angle = snap ? Math.Round(turnAngle / 15.0) * 15.0 : turnAngle;
            switch (activeRing)
            {
                case RingAxis.Pitch:
                    previewPitch = HalfTurn(angle);
                    break;
                case RingAxis.Bank:
                    previewBank = HalfTurn(angle);
                    break;
                default:
                    if (TurnsGroup)
                        groupTurn = HalfTurn(angle);
                    else
                        previewHeading = (angle % 360.0 + 360.0) % 360.0;
                    break;
            }
            ShowAngle(position);
        }

        /// <summary>Starts turning the selection together around its middle, by the rotation handle or the heading ring.</summary>
        private void StartGroupTurn(DragMode mode, int pointerId, Vector2 position)
        {
            SelectionMiddle(out groupPivotX, out groupPivotY);
            groupTurn = 0.0;
            BeginDrag(mode, pointerId, position);
        }

        /// <summary>An angle between -180° and 180°.</summary>
        private static double HalfTurn(double degrees)
        {
            return degrees - 360.0 * Math.Floor((degrees + 180.0) / 360.0);
        }

        /// <summary>Shows the angle of the ring being dragged next to the pointer.</summary>
        private void ShowAngle(Vector2 position)
        {
            if (TurnsGroup)
            {
                ShowDragLabel(position, Loc.T("canvas.angle.turn", ("degrees", groupTurn)));
                return;
            }
            var name = activeRing == RingAxis.Pitch ? "canvas.angle.pitch" : activeRing == RingAxis.Bank ? "canvas.angle.bank" : "canvas.angle.heading";
            var value = activeRing == RingAxis.Pitch ? previewPitch : activeRing == RingAxis.Bank ? previewBank : previewHeading;
            ShowDragLabel(position, Loc.T(name, ("degrees", value))); // i18n:keys
        }

        /// <summary>Shows what a drag changes, such as an angle or an offset, next to the pointer.</summary>
        private void ShowDragLabel(Vector2 position, string text)
        {
            angleLabel.text = text;
            angleLabel.style.left = position.x + 16f;
            angleLabel.style.top = position.y - 28f;
            angleLabel.style.display = DisplayStyle.Flex;
        }

        /// <summary>Highlights the ring or arrow under the pointer, so it is clear what a drag would take.</summary>
        private void UpdateHoveredHandles(Vector2 position)
        {
            var ring = RingAxis.None;
            if (ThreeDimensional && hasView && summary != null)
                RingAt(OrbitCamera(), position, out ring, out _);
            ArrowAt(position, out var arrow);
            if (ring == hoveredRing && arrow == hoveredArrow)
                return;
            hoveredRing = ring;
            hoveredArrow = arrow;
            MarkDirtyRepaint();
        }

        /// <summary>
        /// The 3D view's overlay: the selected tile's border on the ground, markers of objects without a model, boxes
        /// around the selected objects, the rotation rings, the placement preview and a selection box.
        /// </summary>
        private void Draw3D(Painter2D painter)
        {
            if (ObjectRenderer == null || layout.width < 1f || layout.height < 1f)
                return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var camera = OrbitCamera();
            DrawTileBorder3D(painter, camera);
            DrawTileAdders(painter);
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasMarkers3D))
                DrawMarkers3D(painter, camera);
            var markersDone = watch.Elapsed.TotalMilliseconds;
            pathShownCount = 0;
            pathProjectMilliseconds = 0.0;
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasPaths3D))
                DrawPaths3D(painter, camera);
            var pathsDone = watch.Elapsed.TotalMilliseconds;
            Draw3DHandles(painter, camera);

            // As from above, slow redraws are reported once per new maximum.
            var milliseconds = (float)watch.Elapsed.TotalMilliseconds;
            if (milliseconds > 50f && milliseconds > slowestDrawMilliseconds * 1.5f)
            {
                slowestDrawMilliseconds = milliseconds;
                Debug.LogWarning("3D view redraw took " + milliseconds.ToString("0") + " ms at " + OrbitDistance.ToString("0") + " m: markers " +
                                 markersDone.ToString("0") + ", paths " + (pathsDone - markersDone).ToString("0") + " (" + pathShownCount + " shown, projecting " +
                                 pathProjectMilliseconds.ToString("0") + "), rest " + (milliseconds - pathsDone).ToString("0") + " ms.");
            }
        }

        /// <summary>The 3D overlay above the paths: road and tool previews, junction markers, selection boxes, arrows and rings.</summary>
        private void Draw3DHandles(Painter2D painter, MapOrbitCamera camera)
        {
            DrawPlacement3D(painter, camera);
            DrawRoad3D(painter, camera);
            DrawPlacementPoints3D(painter, camera);
            DrawJunctionMarkers3D(painter, camera);
            DrawSignalRoutes(painter, default, camera);
            DrawSwitchBranches(painter, camera);
            DrawRouteSwitchMarks(painter, camera);
            DrawSignalMovements(painter, camera);
            DrawTrafficHighlight(painter, camera);
            DrawPriorityHandles(painter, camera);
            DrawTrafficLabels3D(painter, camera);
            DrawLaneEnds(painter, camera);
            DrawBox(painter);
            DrawSelectedSplines3D(painter, camera);
            painter.lineWidth = 1.5f;
            painter.strokeColor = selectedObjectColor;
            for (var index = 0; index < selection.Count && index < 200; index++)
                if (ObjectRenderer.TryGetPlacement(selection[index].Record, out var frame, out var bounds))
                    DrawBoundingBox(painter, camera, frame, bounds);
            DrawArrows(painter);

            if (!TryGetRings(camera, out var centre, out var radius))
                return;
            CurrentOrientation(out var heading, out var pitch, out _);
            var turning = dragMode == DragMode.Turn;
            foreach (var axis in VisibleRings())
            {
                var colour = axis == RingAxis.Pitch ? PitchRingColor : axis == RingAxis.Bank ? BankRingColor : HeadingRingColor;
                var emphasised = turning ? axis == activeRing : axis == hoveredRing;
                if (turning && !emphasised)
                    colour.a = 0.35f;
                painter.strokeColor = colour;
                painter.lineWidth = emphasised ? 4f : 2.5f;
                StrokeWorldLine(painter, camera, RingPoints(centre, RingNormal(axis, heading, pitch), radius));
            }
        }

        /// <summary>The selected splines as a line along their centre, at their height just above the surface (ADR 098, M5).</summary>
        private void DrawSelectedSplines3D(Painter2D painter, MapOrbitCamera camera)
        {
            if (selectedSpline == null && moreSelectedSplines.Count == 0)
                return;
            painter.strokeColor = selectedObjectColor;
            painter.lineWidth = 4f;
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            var shown = new List<SplinePath>(moreSelectedSplines.Count + 1);
            if (selectedSpline != null && splineByRecord.TryGetValue(selectedSpline, out var main))
                shown.Add(main);
            foreach (var more in moreSelectedSplines)
                if (!ReferenceEquals(more, selectedSpline) && splineByRecord.TryGetValue(more, out var other))
                    shown.Add(other);
            foreach (var path in shown)
            {
                var lift = path.Ribbon != null ? (float)path.Ribbon.Lift : 0f;
                var last = path.Points.Length - 1;
                var heights = new List<Vector3>(path.Points.Length);
                for (var index = 0; index <= last; index++)
                    heights.Add(new Vector3(path.Points[index].x, path.Heights[index] + lift + 0.15f,
                        path.Points[index].y));
                StrokeWorldLine(painter, camera, heights, true);
            }
        }

        /// <summary>A world point on the ground at a map position, lifted a little so it is not hidden in the terrain.</summary>
        private Vector3 OnGround(Vector2 map, float lift)
        {
            return new Vector3(map.x, (GroundHeight != null ? GroundHeight(map) : 0f) + lift, map.y);
        }

        /// <summary>Draws a line through world points, leaving gaps where points lie behind the camera.</summary>
        private void StrokeWorldLine(Painter2D painter, MapOrbitCamera camera, IEnumerable<Vector3> points, bool haloed = false)
        {
            painter.BeginPath();
            var open = false;
            foreach (var point in points)
            {
                if (!camera.TryProject(point, out var screen))
                {
                    open = false;
                    continue;
                }
                if (open)
                    painter.LineTo(screen);
                else
                    painter.MoveTo(screen);
                open = true;
            }
            StrokeHaloed(painter, haloed);
        }

        /// <summary>The selected tile's border, following the ground every few metres.</summary>
        private void DrawTileBorder3D(Painter2D painter, MapOrbitCamera camera)
        {
            if (selectedTile == null)
                return;
            var groundVersion = GroundVersion != null ? GroundVersion() : 0;
            if (borderTile != selectedTile || borderGroundVersion != groundVersion)
            {
                borderTile = selectedTile;
                borderGroundVersion = groundVersion;
                var rect = TileRect(selectedTile);
                const int steps = 40;
                var corners = new[] { new Vector2(rect.xMin, rect.yMin), new Vector2(rect.xMax, rect.yMin), new Vector2(rect.xMax, rect.yMax), new Vector2(rect.xMin, rect.yMax) };
                borderPoints.Clear();
                for (var side = 0; side < 4; side++)
                    for (var step = 0; step < steps; step++)
                        borderPoints.Add(OnGround(Vector2.Lerp(corners[side], corners[(side + 1) % 4], (float)step / steps), 0.3f));
                borderPoints.Add(borderPoints[0]);
            }
            painter.strokeColor = selectedTileColor;
            painter.lineWidth = 2f;
            StrokeWorldLine(painter, camera, borderPoints);
        }

        /// <summary>Objects without a model: a dot and a short line in their heading, light when selected.</summary>
        private void DrawMarkers3D(Painter2D painter, MapOrbitCamera camera)
        {
            painter.lineWidth = 1.5f;
            foreach (var marker in Markers(camera))
                DrawObjectMarker3D(painter, camera, marker, selectedRecords.Contains(marker.Record));

            // A selection hidden by radius still has its marker, but is not a picking candidate.
            var window = CurrentVisibilityWindow();
            if (hasModel != null && window.IsLimited)
                foreach (var item in selection)
                    if (!window.ContainsTile(item.Tile.X, item.Tile.Y) && TryGetMarker(camera, item.Tile, item.Record, out var marker))
                        DrawObjectMarker3D(painter, camera, marker, true);
        }

        private void DrawObjectMarker3D(Painter2D painter, MapOrbitCamera camera, Marker marker, bool selected)
        {
            painter.strokeColor = selected ? selectedObjectColor : (Color)objectColor;
            painter.fillColor = painter.strokeColor;
            painter.BeginPath();
            painter.Arc(marker.Screen, selected ? 5f : 3.5f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
            painter.Fill();
            var heading = (float)(marker.Record.HeadingDegrees * Math.PI / 180.0);
            var ahead = marker.World + new Vector3(Mathf.Sin(heading), 0f, Mathf.Cos(heading)) * 1.5f;
            if (camera.TryProject(ahead, out var tip))
            {
                painter.BeginPath();
                painter.MoveTo(marker.Screen);
                painter.LineTo(tip);
                painter.Stroke();
            }
        }

        /// <summary>The placement preview on the ground under the pointer: the outline in its heading and a heading line.</summary>
        private void DrawPlacement3D(Painter2D painter, MapOrbitCamera camera)
        {
            if (placementAsset == null || !PlacementPosition.HasValue)
                return;
            if (placementGroup != null)
            {
                painter.strokeColor = placementColor;
                painter.lineWidth = 2f;
                foreach (var pair in GroupPositions(PlacementPosition.Value, out var turn))
                {
                    var itemHeading = (float)((pair.Key.HeadingDegrees + turn) * Math.PI / 180.0);
                    var itemSin = Mathf.Sin(itemHeading);
                    var itemCos = Mathf.Cos(itemHeading);
                    if (footprints.TryGetValue(pair.Key.Asset, out var groupFootprint))
                        foreach (var contour in groupFootprint.Contours)
                        {
                            var corners = new List<Vector3>(contour.Length + 1);
                            foreach (var local in contour)
                                corners.Add(OnGround(ObjectToMap(local, pair.Value, itemSin, itemCos), 0.2f));
                            if (corners.Count > 0)
                                corners.Add(corners[0]);
                            StrokeWorldLine(painter, camera, corners);
                        }
                    else
                        StrokeWorldLine(painter, camera, new[] { OnGround(pair.Value, 0.2f), OnGround(pair.Value + new Vector2(itemSin, itemCos) * 2f, 0.2f) });
                }
                return;
            }
            var position = PlacementPosition.Value;
            var heading = (float)(PlacementPreviewHeading * Math.PI / 180.0);
            var sin = Mathf.Sin(heading);
            var cos = Mathf.Cos(heading);
            painter.strokeColor = placementColor;
            painter.lineWidth = 2f;
            if (footprints.TryGetValue(placementAsset, out var footprint))
            {
                foreach (var contour in footprint.Contours)
                {
                    var points = new List<Vector3>(contour.Length + 1);
                    foreach (var local in contour)
                        points.Add(OnGround(ObjectToMap(local, position, sin, cos), 0.2f));
                    if (points.Count > 0)
                        points.Add(points[0]);
                    StrokeWorldLine(painter, camera, points);
                }
            }
            var length = Mathf.Max(2f, footprint?.Radius ?? 0f);
            StrokeWorldLine(painter, camera, new[] { OnGround(position, 0.2f), OnGround(position + new Vector2(sin, cos) * length, 0.2f) });
        }

        private static readonly int[] BoxEdges = { 0, 1, 1, 3, 3, 2, 2, 0, 4, 5, 5, 7, 7, 6, 6, 4, 0, 4, 1, 5, 2, 6, 3, 7 };

        /// <summary>
        /// Strokes the current path; with <paramref name="haloed"/> a dark, wider stroke goes under it first, so a light
        /// selection stays visible over a bright aerial image as well as over the dark ground (ADR 098, M6 step 6).
        /// </summary>
        private void StrokeHaloed(Painter2D painter, bool haloed)
        {
            if (haloed)
            {
                var colour = painter.strokeColor;
                var width = painter.lineWidth;
                painter.strokeColor = selectionHaloColor;
                painter.lineWidth = width + 3f;
                painter.Stroke();
                painter.strokeColor = colour;
                painter.lineWidth = width;
            }
            painter.Stroke();
        }

        private void DrawBoundingBox(Painter2D painter, MapOrbitCamera camera, Matrix4x4 frame, Bounds bounds)
        {
            var corners = new Vector2[8];
            var visible = new bool[8];
            for (var index = 0; index < 8; index++)
            {
                var local = new Vector3((index & 1) == 0 ? bounds.min.x : bounds.max.x, (index & 2) == 0 ? bounds.min.y : bounds.max.y,
                    (index & 4) == 0 ? bounds.min.z : bounds.max.z);
                visible[index] = camera.TryProject(frame.MultiplyPoint3x4(local), out corners[index]);
            }
            painter.BeginPath();
            for (var edge = 0; edge < BoxEdges.Length; edge += 2)
            {
                var a = BoxEdges[edge];
                var b = BoxEdges[edge + 1];
                if (!visible[a] || !visible[b])
                    continue;
                painter.MoveTo(corners[a]);
                painter.LineTo(corners[b]);
            }
            StrokeHaloed(painter, true);
        }

        /// <param name="anchor">The object under the pointer; the whole selection moves by its offset.</param>
        private void StartObjectDrag(DragMode mode, OmsiObjectRecord anchor, int pointerId, Vector2 position)
        {
            dragStartLocalX = anchor.LocalX;
            dragStartLocalY = anchor.LocalY;
            previewLocalX = anchor.LocalX;
            previewLocalY = anchor.LocalY;
            previewHeading = anchor.HeadingDegrees;
            previewPitch = anchor.PitchDegrees;
            previewBank = anchor.BankDegrees;
            previewHeightOffset = 0.0;
            BeginDrag(mode, pointerId, position);
        }

        private void BeginDrag(DragMode mode, int pointerId, Vector2 position)
        {
            dragMode = mode;
            dragPointerId = pointerId;
            dragStartPointer = position;
            dragLastPointer = position;
            cameraDragMoved = false;
            this.CapturePointer(pointerId);
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            // UI Toolkit reports a second pressed button during a captured drag as a move that names the button.
            if (dragMode == DragMode.JunctionArm && evt.button == 1)
            {
                CancelDrag();
                evt.StopPropagation();
                return;
            }
            var position = (Vector2)evt.localPosition;
            hoverPosition = position;
            PointerShift = evt.shiftKey;
            if (pointerBadge != null && pointerBadgeIcon != null)
                MovePointerBadge(position);
            if (ReportGroundPointer && GroundPointerMoved != null)
            {
                if (!ThreeDimensional)
                    GroundPointerMoved(ScreenToMap(position));
                else if (hasView && summary != null)
                {
                    var under = GroundPoint(OrbitCamera().RayThrough(position));
                    GroundPointerMoved(under.HasValue ? new Vector2(under.Value.x, under.Value.z) : (Vector2?)null);
                }
            }
            if (dragMode == DragMode.None || evt.pointerId != dragPointerId)
            {
                if (roadMode && !ThreeDimensional)
                {
                    var world = ScreenToMap(position);
                    RoadPointerMoved?.Invoke(world.x + originX, world.y + originY);
                }
                else if (roadMode && hasView && summary != null)
                {
                    var ground = GroundPoint(OrbitCamera().RayThrough(position));
                    if (ground.HasValue)
                        RoadPointerMoved?.Invoke(ground.Value.x + originX, ground.Value.z + originY);
                }
                SetPlacementPointer(position, evt.altKey);
                UpdateHoveredHandles(position);
                UpdateHoveredAdder(position);
                return;
            }

            switch (dragMode)
            {
                case DragMode.Orbit:
                    var turn = position - dragLastPointer;
                    if (FreeLookCamera)
                        LookOrbitInPlace(OrbitYaw + turn.x * 0.3f, OrbitPitch + turn.y * 0.3f);
                    else
                        SetOrbit(OrbitYaw + turn.x * 0.3f, OrbitPitch + turn.y * 0.3f, OrbitDistance);
                    break;
                case DragMode.OrbitPan:
                    // The ground follows the pointer: forward and right of the camera on the map.
                    var shift = (position - dragLastPointer) * OrbitDistance * 0.0015f;
                    var yaw = OrbitYaw * Mathf.Deg2Rad;
                    var forward = new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw));
                    var right = new Vector2(Mathf.Cos(yaw), -Mathf.Sin(yaw));
                    OrbitTarget += forward * shift.y - right * shift.x;
                    break;
                case DragMode.SplineEnd:
                    var dragged = ScreenToMap(position);
                    SplineEndDragged?.Invoke(dragged.x + originX, dragged.y + originY, evt.altKey);
                    break;
                case DragMode.JunctionArm:
                    if (!ArmDragMoved && Vector2.Distance(position, dragStartPointer) >= DragThreshold)
                        ArmDragMoved = true;
                    var turned = ScreenToMap(position);
                    ArmDragged?.Invoke(turned.x + originX, turned.y + originY, evt.altKey);
                    break;
                case DragMode.MarkingPoint:
                    if (!markingDragMoved && Vector2.Distance(position, dragStartPointer) >= DragThreshold)
                        markingDragMoved = true;
                    if (markingDragMoved)
                    {
                        var carried = ScreenToMap(position);
                        MarkingPointDragged?.Invoke(carried.x + originX, carried.y + originY, evt.shiftKey);
                    }
                    break;
                case DragMode.Pan:
                    var delta = position - dragLastPointer;
                    center += new Vector2(-delta.x, delta.y) * metersPerPixel;
                    isFitted = false;
                    break;
                case DragMode.MovePending:
                    if (Vector2.Distance(position, dragStartPointer) >= DragThreshold)
                        dragMode = DragMode.Move;
                    break;
            }

            if (dragMode == DragMode.Move && activeArrow != MoveAxis.None)
            {
                UpdateArrowMove(position, evt.shiftKey);
            }
            else if (dragMode == DragMode.Move && ThreeDimensional)
            {
                // The grabbed point slides over its horizontal plane; the objects keep their height over the ground.
                if (TryIntersectHorizontal(OrbitCamera().RayThrough(position), moveGrabPoint.y, out var point))
                {
                    previewLocalX = dragStartLocalX + (point.x - moveGrabPoint.x);
                    previewLocalY = dragStartLocalY + (point.z - moveGrabPoint.z);
                }
            }
            else if (dragMode == DragMode.Move)
            {
                var moved = position - dragStartPointer;
                previewLocalX = dragStartLocalX + moved.x * metersPerPixel;
                previewLocalY = dragStartLocalY - moved.y * metersPerPixel;
            }
            else if (dragMode == DragMode.Turn)
            {
                UpdateTurn(position, evt.shiftKey);
            }
            else if (dragMode == DragMode.Rotate)
            {
                var direction = position - RotationOriginScreen();
                if (direction.sqrMagnitude > 4f)
                {
                    var heading = Math.Atan2(direction.x, -direction.y) * 180.0 / Math.PI;
                    if (evt.shiftKey)
                        heading = Math.Round(heading / 15.0) * 15.0;
                    if (TurnsGroup)
                    {
                        groupTurn = HalfTurn(heading);
                        ShowAngle(position);
                    }
                    else
                    {
                        previewHeading = (heading % 360.0 + 360.0) % 360.0;
                    }
                }
            }

            dragLastPointer = position;
            if (!cameraDragMoved && Vector2.Distance(position, dragStartPointer) >= DragThreshold)
                cameraDragMoved = true;
            if (dragMode == DragMode.Move)
                MovePreviewed?.Invoke(selection, previewLocalX - dragStartLocalX, previewLocalY - dragStartLocalY, previewHeightOffset);
            else if (IsTurningGroup)
                GroupTurnPreviewed?.Invoke(GroupTurnEdits());
            else if (dragMode == DragMode.Rotate)
                HeadingPreviewed?.Invoke(selectedTile, selectedObject, previewHeading);
            else if (dragMode == DragMode.Turn)
                OrientationPreviewed?.Invoke(PrimaryTile(), selectedObject, previewHeading, previewPitch, previewBank);
            MarkDirtyRepaint();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (dragMode == DragMode.None && roadMode && evt.button == 0)
            {
                RoadReleased?.Invoke();
                return;
            }
            if (dragMode == DragMode.None || evt.pointerId != dragPointerId)
                return;

            var finished = dragMode;
            if (finished == DragMode.SplineEnd)
            {
                var dropped = ScreenToMap((Vector2)evt.localPosition);
                EndDrag();
                SplineEndDropped?.Invoke(dropped.x + originX, dropped.y + originY, evt.altKey);
                MarkDirtyRepaint();
                evt.StopPropagation();
                return;
            }
            if (finished == DragMode.JunctionArm)
            {
                var released = ScreenToMap((Vector2)evt.localPosition);
                EndDrag();
                if (Vector2.Distance((Vector2)evt.localPosition, dragStartPointer) >= DragThreshold)
                    ArmDragMoved = true;
                ArmDropped?.Invoke(released.x + originX, released.y + originY, evt.altKey);
                ArmGrabbed = false;
                MarkDirtyRepaint();
                evt.StopPropagation();
                return;
            }
            if (finished == DragMode.MarkingPoint)
            {
                var moved = markingDragMoved;
                var letGo = ScreenToMap(moved ? (Vector2)evt.localPosition : dragStartPointer);
                EndDrag();
                if (moved)
                    MarkingPointDropped?.Invoke(letGo.x + originX, letGo.y + originY, evt.shiftKey);
                else
                {
                    MarkingPointDragCancelled?.Invoke();
                    RoadClickedWithShift?.Invoke(letGo.x + originX, letGo.y + originY, evt.shiftKey);
                    RoadClicked?.Invoke(letGo.x + originX, letGo.y + originY);
                }
                MarkDirtyRepaint();
                evt.StopPropagation();
                return;
            }
            List<MapObjectEdit> edits = null;
            if (finished == DragMode.Move)
            {
                edits = new List<MapObjectEdit>();
                foreach (var item in selection)
                {
                    edits.Add(new MapObjectEdit
                    {
                        Tile = item.Tile,
                        Record = item.Record,
                        LocalX = item.Record.LocalX + previewLocalX - dragStartLocalX,
                        LocalY = item.Record.LocalY + previewLocalY - dragStartLocalY,
                        Height = item.Record.Height + previewHeightOffset,
                        HeadingDegrees = item.Record.HeadingDegrees,
                        PitchDegrees = item.Record.PitchDegrees,
                        BankDegrees = item.Record.BankDegrees
                    });
                }
            }
            else if (IsTurningGroup)
            {
                edits = GroupTurnEdits();
            }
            else if (finished == DragMode.Rotate)
            {
                edits = new List<MapObjectEdit>
                {
                    new MapObjectEdit
                    {
                        Tile = selectedTile, Record = selectedObject, LocalX = selectedObject.LocalX, LocalY = selectedObject.LocalY,
                        Height = selectedObject.Height, HeadingDegrees = previewHeading,
                        PitchDegrees = selectedObject.PitchDegrees, BankDegrees = selectedObject.BankDegrees
                    }
                };
            }
            else if (finished == DragMode.Turn)
            {
                edits = new List<MapObjectEdit>
                {
                    new MapObjectEdit
                    {
                        Tile = PrimaryTile(), Record = selectedObject, LocalX = selectedObject.LocalX, LocalY = selectedObject.LocalY,
                        Height = selectedObject.Height, HeadingDegrees = previewHeading, PitchDegrees = previewPitch, BankDegrees = previewBank
                    }
                };
            }
            var splinesOnly = finished == DragMode.Box && boxSplinesOnly;
            var boxed = finished != DragMode.Box ? null
                : splinesOnly ? new List<MapSelectionItem>()
                : ThreeDimensional ? ObjectsInBox3D(dragStartPointer, dragLastPointer)
                : ObjectsInBox(dragStartPointer, dragLastPointer);
            // A box with no objects in it takes the splines it touches (objects come first: a box over a town would otherwise take every road);
            // a Shift box skips the objects and takes the splines alone.
            var boxedSplines = boxed != null && boxed.Count == 0
                ? (ThreeDimensional ? SplinesInBox3D(dragStartPointer, dragLastPointer) : SplinesInBox(dragStartPointer, dragLastPointer))
                : null;
            var member = finished == DragMode.MovePending ? clickedMember : null;
            var position = (Vector2)evt.localPosition;
            var rightClick = evt.button == 1 && rightClickCandidate && (finished == DragMode.Pan || finished == DragMode.Orbit) &&
                             Vector2.Distance(position, rightDownPosition) <= RightClickSlack;
            rightClickCandidate = false;
            EndDrag();

            if (edits != null)
                ObjectsEdited?.Invoke(edits);
            if (boxedSplines != null && boxedSplines.Count > 0)
                SplinesBoxSelected?.Invoke(boxedSplines);
            else if (boxed != null)
                ObjectsBoxSelected?.Invoke(boxed);
            if (member != null)
                ObjectSelected?.Invoke(member.Tile, member.Record);
            if (rightClick)
                RequestContext(position);
            MarkDirtyRepaint();
            evt.StopPropagation();
        }

        /// <summary>Remembers a right button press as a possible right-click; tools that use the map's clicks (roads, placing, picking a point) get none.</summary>
        private void NoteRightPress(int button, Vector2 position)
        {
            rightClickCandidate = button == 1 && !roadMode && placementAsset == null && !pickingPoint;
            rightDownPosition = position;
        }

        /// <summary>Finds what lies under a right-click, from above or in 3D, and asks the shell for its context menu.</summary>
        private void RequestContext(Vector2 position)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var hit = HitAt(position);
            LastHitMilliseconds = watch.Elapsed.TotalMilliseconds;
            if (hit != null)
                ContextRequested?.Invoke(hit);
        }

        /// <summary>
        /// What lies under the pointer if it is over the map (the hit a right-click there would give; its tile and tile-local position are set
        /// even for empty ground), for keys that act on the element under the pointer. False when the pointer is elsewhere or off the tiles.
        /// </summary>
        public bool TryPointerHit(out MapContextHit hit)
        {
            hit = hoverPosition.HasValue ? HitAt(hoverPosition.Value) : null;
            return hit != null;
        }

        /// <summary>The last place of the pointer over the map in the map's own coordinates; null while it is outside.</summary>
        private Vector2? hoverPosition;

        private MapContextHit HitAt(Vector2 position)
        {
            if (summary == null || !hasView)
                return null;
            var hit = new MapContextHit { ScreenPosition = this.LocalToWorld(position) };
            Vector2 map;
            if (ThreeDimensional)
            {
                var camera = OrbitCamera();
                var phase = System.Diagnostics.Stopwatch.StartNew();
                var ground = GroundPoint(camera.RayThrough(position));
                LastGroundMilliseconds = phase.Elapsed.TotalMilliseconds;
                phase.Restart();
                var spot = ground;
                var objectPicked = TryPick3D(camera, position, out var tile3D, out var item3D, out _);
                LastObjectPickMilliseconds = phase.Elapsed.TotalMilliseconds;
                LastSplinePickMilliseconds = 0.0;
                if (objectPicked)
                {
                    hit.Tile = tile3D;
                    hit.Object = item3D;
                }
                else if (TryPickSpline3D(camera, camera.RayThrough(position), ground, out var splineTile3D, out var spline3D, out var splinePoint))
                {
                    // The spot on the road surface, which differs from the ground under the pointer on a bridge.
                    hit.Tile = splineTile3D;
                    hit.Spline = spline3D;
                    spot = splinePoint;
                }
                if (!spot.HasValue)
                {
                    if (hit.Object == null)
                        return null;
                    map = ToMap(hit.Tile, hit.Object.LocalX, hit.Object.LocalY);
                }
                else
                    map = new Vector2(spot.Value.x, spot.Value.z);
            }
            else
            {
                map = ScreenToMap(position);
                if (TryPickObject(position, out var tile, out var item))
                {
                    hit.Tile = tile;
                    hit.Object = item;
                }
                else if (TryPickSpline(position, out var splineTile, out var spline))
                {
                    hit.Tile = splineTile;
                    hit.Spline = spline;
                }
            }
            if (hit.Tile == null)
                hit.Tile = VisibleTileAt(map);
            if (hit.Tile == null)
                return null;
            var rect = TileRect(hit.Tile);
            hit.LocalX = Math.Round(map.x - rect.xMin, 2);
            hit.LocalY = Math.Round(map.y - rect.yMin, 2);
            return hit;
        }

        /// <summary>Where an object stands on the screen in the view from above, in panel coordinates; false in 3D or before the first view.</summary>
        public bool TryScreenPosition(OmsiTileSummary tile, OmsiObjectRecord item, out Vector2 screen)
        {
            screen = default;
            if (summary == null || !hasView || ThreeDimensional || tile == null || item == null)
                return false;
            screen = this.LocalToWorld(MapToScreen(ToMap(tile, item.LocalX, item.LocalY)));
            return true;
        }

        /// <summary>
        /// The selection box of a Ctrl+drag, or of a Shift+drag with <paramref name="splinesOnly"/>, between two panel positions, for the
        /// command line (<c>-boxSelect</c>); same result as dragging.
        /// </summary>
        internal void SelectBoxAtPanel(Vector2 firstPanel, Vector2 secondPanel, bool splinesOnly = false)
        {
            if (summary == null || !hasView)
                return;
            var first = this.WorldToLocal(firstPanel);
            var second = this.WorldToLocal(secondPanel);
            var objects = splinesOnly ? new List<MapSelectionItem>() : ThreeDimensional ? ObjectsInBox3D(first, second) : ObjectsInBox(first, second);
            if (objects.Count == 0)
            {
                var found = ThreeDimensional ? SplinesInBox3D(first, second) : SplinesInBox(first, second);
                if (found.Count > 0)
                {
                    SplinesBoxSelected?.Invoke(found);
                    return;
                }
            }
            ObjectsBoxSelected?.Invoke(objects);
        }

        /// <summary>Splines whose line touches the box between two screen points, seen from above.</summary>
        private List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> SplinesInBox(Vector2 first, Vector2 second)
        {
            CompleteSplineCache();
            var a = ScreenToMap(first);
            var b = ScreenToMap(second);
            var box = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
            var result = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
            var window = CurrentVisibilityWindow();
            foreach (var spline in QuerySplines(box, window))
            {
                if (!window.ContainsTile(spline.Tile.X, spline.Tile.Y) || !Touches(spline.Bounds, box))
                    continue;
                for (var index = 1; index < spline.Points.Length; index++)
                {
                    var from = spline.Points[index - 1];
                    var to = spline.Points[index];
                    if (OmsiSplineRayPicker.SegmentTouchesRectangle(box.xMin, box.yMin, box.xMax, box.yMax, from.x, from.y, to.x, to.y))
                    {
                        result.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(spline.Tile, spline.Record));
                        break;
                    }
                }
            }
            return result;
        }

        /// <summary>Splines whose line, projected onto the screen, touches the box between two element positions in 3D.</summary>
        private List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> SplinesInBox3D(Vector2 first, Vector2 second)
        {
            CompleteSplineCache();
            var box = Rect.MinMaxRect(Mathf.Min(first.x, second.x), Mathf.Min(first.y, second.y), Mathf.Max(first.x, second.x),
                Mathf.Max(first.y, second.y));
            var camera = OrbitCamera();
            var result = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
            var window = CurrentVisibilityWindow();
            foreach (var spline in ProjectedSplines(camera, box, window))
            {
                if (!window.ContainsTile(spline.Tile.X, spline.Tile.Y))
                    continue;
                var count = spline.Points.Length;
                Vector2? previous = null;
                for (var index = 0; index < count; index++)
                {
                    var height = spline.Heights[index];
                    var point = spline.Points[index];
                    Vector2? current = camera.TryProject(new Vector3(point.x, height, point.y), out var screen) ? screen : (Vector2?)null;
                    var touches = current.HasValue && (previous.HasValue
                        ? OmsiSplineRayPicker.SegmentTouchesRectangle(box.xMin, box.yMin, box.xMax, box.yMax, previous.Value.x, previous.Value.y, current.Value.x, current.Value.y)
                        : box.Contains(current.Value));
                    previous = current;
                    if (touches)
                    {
                        result.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(spline.Tile, spline.Record));
                        break;
                    }
                }
            }
            return result;
        }

        /// <summary>Objects whose position lies inside the box between two screen points.</summary>
        private List<MapSelectionItem> ObjectsInBox(Vector2 first, Vector2 second)
        {
            var a = ScreenToMap(first);
            var b = ScreenToMap(second);
            var box = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
            var result = new List<MapSelectionItem>();
            var window = CurrentVisibilityWindow();
            foreach (var tile in summary.Tiles)
            {
                if (!window.ContainsTile(tile.X, tile.Y))
                    continue;
                foreach (var item in tile.Objects)
                    if (box.Contains(ToMap(tile, item.LocalX, item.LocalY)))
                        result.Add(new MapSelectionItem { Tile = tile, Record = item });
            }
            return result;
        }

        /// <summary>Cancels a running handle drag (road piece or junction arm) like Esc, e.g. when undo or redo changes the working copy under it.</summary>
        public void CancelArmDrag()
        {
            if (dragMode == DragMode.JunctionArm)
                CancelDrag();
        }

        private void CancelDrag()
        {
            if (dragMode == DragMode.None)
                return;
            var splineEnd = dragMode == DragMode.SplineEnd;
            var arm = dragMode == DragMode.JunctionArm;
            var markingPoint = dragMode == DragMode.MarkingPoint;
            EndDrag();
            if (arm)
                ArmGrabbed = false;
            if (splineEnd)
                SplineEndDragCancelled?.Invoke();
            if (arm)
                ArmDragCancelled?.Invoke();
            if (markingPoint)
                MarkingPointDragCancelled?.Invoke();
            MarkDirtyRepaint();
        }

        private void EndDrag()
        {
            // Reset first: releasing the capture raises PointerCaptureOutEvent, which must find no drag in progress.
            var pointerId = dragPointerId;
            var previewed = IsDraggingObject();
            dragMode = DragMode.None;
            dragPointerId = -1;
            clickedMember = null;
            activeRing = RingAxis.None;
            activeArrow = MoveAxis.None;
            previewHeightOffset = 0.0;
            angleLabel.style.display = DisplayStyle.None;
            if (pointerId >= 0 && this.HasPointerCapture(pointerId))
                this.ReleasePointer(pointerId);
            if (previewed)
                PreviewEnded?.Invoke();
        }

        private void OnWheel(WheelEvent evt)
        {
            if (WheelZoom((Vector2)evt.localMousePosition, evt.delta.y))
                evt.StopPropagation();
        }

        /// <summary>One wheel step at a position of the element (positive delta zooms out); false when there is no view to zoom. Also used by the check run.</summary>
        internal bool WheelZoom(Vector2 position, float deltaY)
        {
            if (summary == null || !hasView)
                return false;
            if (ThreeDimensional)
                SetOrbit(OrbitYaw, OrbitPitch, OrbitDistance * (deltaY > 0f ? 1.15f : 1f / 1.15f));
            else
                ZoomAround(position, deltaY > 0f ? 1f / 1.25f : 1.25f);
            return true;
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape && dragMode != DragMode.None)
            {
                CancelDrag();
                evt.StopPropagation();
            }
        }

        private void ZoomAround(Vector2 screen, float factor)
        {
            if (summary == null || !hasView || factor <= 0f)
                return;

            var anchor = ScreenToMap(screen);
            var maximum = Mathf.Max(mapBounds.width, mapBounds.height) / 50f;
            metersPerPixel = Mathf.Clamp(metersPerPixel / factor, 0.01f, Mathf.Max(0.05f, maximum));
            // Keep the point under the cursor in place.
            var after = ScreenToMap(screen);
            center += anchor - after;
            isFitted = false;
            MarkDirtyRepaint();
        }

        private void OnGeometryChanged(GeometryChangedEvent evt)
        {
            // The 3D camera keeps its place when the view changes size.
            if ((!hasView || isFitted) && summary != null && !ThreeDimensional)
                FitToMap();
            MarkDirtyRepaint();
        }

        private bool TryPickObject(Vector2 screen, out OmsiTileSummary pickedTile, out OmsiObjectRecord pickedItem)
        {
            pickedTile = null;
            pickedItem = null;
            var nearest = PickRadius;
            var map = ScreenToMap(screen);
            var reach = PickRadius * metersPerPixel;
            var window = CurrentVisibilityWindow();
            foreach (var tile in summary.Tiles)
            {
                if (!window.ContainsTile(tile.X, tile.Y))
                    continue;
                foreach (var item in tile.Objects)
                {
                    var position = ToMap(tile, item.LocalX, item.LocalY);
                    if (Mathf.Abs(position.x - map.x) > reach || Mathf.Abs(position.y - map.y) > reach)
                        continue;
                    var distance = Vector2.Distance(MapToScreen(position), screen);
                    if (distance <= nearest)
                    {
                        nearest = distance;
                        pickedTile = tile;
                        pickedItem = item;
                    }
                }
            }
            if (pickedItem != null || footprints.Count == 0 || metersPerPixel > OutlineMetersPerPixel)
                return pickedItem != null;

            // No marker nearby: take the smallest outline that contains the point. The objects by tile hold each one's
            // outline and the bounds of its tile's outlines, so tiles far from the point are passed over.
            var smallest = float.MaxValue;
            foreach (var group in ObjectsByTile())
            {
                var tile = group.Tile;
                if (!window.ContainsTile(tile.X, tile.Y) || map.x < group.Bounds.xMin || map.x > group.Bounds.xMax ||
                    map.y < group.Bounds.yMin || map.y > group.Bounds.yMax)
                    continue;
                for (var index = 0; index < group.Records.Length; index++)
                {
                    var footprint = group.Footprints[index];
                    if (footprint == null || footprint.Area >= smallest)
                        continue;
                    var item = group.Records[index];
                    var position = ToMap(tile, item.LocalX, item.LocalY);
                    if (Mathf.Abs(position.x - map.x) > footprint.Radius || Mathf.Abs(position.y - map.y) > footprint.Radius)
                        continue;
                    var heading = (float)(item.HeadingDegrees * Math.PI / 180.0);
                    // Map to object frame: the inverse rotation of ObjectToMap.
                    var dx = map.x - position.x;
                    var dy = map.y - position.y;
                    var local = new Vector2(dx * Mathf.Cos(heading) - dy * Mathf.Sin(heading), dx * Mathf.Sin(heading) + dy * Mathf.Cos(heading));
                    if (Contains(footprint.Contours, local))
                    {
                        smallest = footprint.Area;
                        pickedTile = tile;
                        pickedItem = item;
                    }
                }
            }
            return pickedItem != null;
        }

        /// <summary>Even-odd test over all contours, so a point in a courtyard is outside.</summary>
        private static bool Contains(Vector2[][] contours, Vector2 point)
        {
            var inside = false;
            foreach (var polygon in contours)
            {
                if (polygon.Length < 3)
                    continue;
                for (int index = 0, previous = polygon.Length - 1; index < polygon.Length; previous = index++)
                {
                    if ((polygon[index].y > point.y) != (polygon[previous].y > point.y) &&
                        point.x < (polygon[previous].x - polygon[index].x) * (point.y - polygon[index].y) /
                        (polygon[previous].y - polygon[index].y) + polygon[index].x)
                        inside = !inside;
                }
            }
            return inside;
        }

        private OmsiTileSummary VisibleTileAt(Vector2 map) => TileAt(map, CurrentVisibilityWindow());

        private OmsiTileSummary TileAt(Vector2 map, TileVisibilityWindow window)
        {
            var x = (int)Math.Floor((map.x + originX) / tileSize);
            var y = (int)Math.Floor((map.y + originY) / tileSize);
            return window.ContainsTile(x, y) && tileByPosition.TryGetValue((x, y), out var tile) ? tile : null;
        }
    }
}
