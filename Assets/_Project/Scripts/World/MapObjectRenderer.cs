using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.Rendering;

namespace OmsiMapEditor.World
{
    /// <summary>A free attachment point of an object on the map: its parent, which point, and its frame and place in world metres.</summary>
    public sealed class MapAttachSpot
    {
        public OmsiTileSummary Tile;
        public int ParentId;
        public string ParentAsset;
        public int PointIndex;
        public double WorldX;
        public double WorldY;
        public double Height;

        /// <summary>The direction the point faces, clockwise from north.</summary>
        public double HeadingDegrees;

        /// <summary>The point's frame relative to the drawing origin.</summary>
        public Matrix4x4 Frame;
    }

    /// <summary>
    /// Draws the scenery objects of a map with their models and textures, seen from above by the ground camera. Every
    /// object kind becomes one mesh with a material per texture; its placements are drawn with GPU instancing. Objects
    /// stand on the terrain unless their height is absolute. Trees are drawn as a disc of their crown. Runs after the
    /// shell, which places the camera in its LateUpdate, so tiles out of view are left out with this frame's view.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public sealed partial class MapObjectRenderer : MonoBehaviour
    {
        /// <summary>Textures are reduced to this edge length; the view from above never needs more.</summary>
        private const int MaximumTextureSize = 1024;

        private const float UploadBudgetMilliseconds = 8f;

        /// <summary>Objects come after the spline surfaces, which they stand on; see-through ones after all others.</summary>
        private const int ObjectQueue = 3150;
        private const int TransparentObjectQueue = 3250;

        /// <summary>Texels at least this opaque are drawn with depth; the blended pass of a material draws the rest.</summary>
        private const float OpaqueAlpha = 0.99f;

        /// <summary>A display whose text a script writes stays empty in the editor; opaque ones show a dark face.</summary>
        private static readonly Color EmptyDisplayColour = new Color(0.08f, 0.08f, 0.08f, 1f);

        private const int InstancesPerCall = 1023;
        private const long MaximumObjectTextureBytes = 1024L * 1024L * 1024L;
        private const float EvictionIntervalSeconds = 2f;

        private sealed class TextureData
        {
            public OmsiCompressedImage Compressed;
            public OmsiImage Image;
            public byte[] Encoded;
            public bool TreeStatsReady;
            public Color TreeColour;
            public Vector4? CrownArea;
            public StbImageSharp.ImageResult Prepared;
            public byte[] UploadPixels;
            public int UploadChannels;
        }

        private sealed class KindData
        {
            public string AssetPath;
            public OmsiObjectModel Model;

            /// <summary>Its place in <see cref="drawOrder"/>: where it first stands on the map, kinds read later after them.</summary>
            public int Rank;

            /// <summary>When its materials were made, counted over the kinds of the map.</summary>
            public int MadeAs;

            /// <summary>Average colour of a tree's opaque texels; white for other objects.</summary>
            public Color TreeColour = Color.white;

            /// <summary>The crown in a tree's side-view texture as offset and size in texture coordinates, or null.</summary>
            public Vector4? CrownArea;

            public string TreeTexturePath;

            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uvs;
            public Bounds MeshBounds;
            public bool HasCrossInstances;
            public bool ModelReady;
            public Mesh Mesh;
            public Material[] Materials;

            /// <summary>Per submesh, the blended pass of a see-through material, or null.</summary>
            public Material[] BlendedMaterials;

            /// <summary>The instances of its visible tiles, gathered from <see cref="Segments"/> when <see cref="Dirty"/>.</summary>
            public Matrix4x4[] Instances = new Matrix4x4[0];
            public int InstanceCount;
            public readonly List<Segment> Segments = new List<Segment>();
            public bool Dirty;

            /// <summary>The box around the model in its placement frame, once asked for.</summary>
            public Bounds? Extent;

            /// <summary>For trees in the 3D view: crossed upright planes standing on the ground, like OMSI draws them.</summary>
            public Material CrossMaterial;

            /// <summary><see cref="CrossMaterial"/> as the one material of the crossed planes, kept so drawing allocates nothing.</summary>
            public Material[] CrossMaterials;

            public Matrix4x4[] CrossInstances = new Matrix4x4[0];

            public readonly List<UnityEngine.Object> Resources = new List<UnityEngine.Object>();
            public readonly HashSet<string> TexturePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public float LastUsedTime;
        }

        /// <summary>Where an editable object is drawn: its instance and its frame, also while a drag previews it.</summary>
        private sealed class Placement
        {
            public KindData Kind;
            public Segment Segment;
            public int Index;
            public OmsiTileSummary Tile;
            public Matrix4x4 Frame;
        }

        private sealed class LoadData
        {
            public readonly List<KindData> Kinds = new List<KindData>();
            public readonly Dictionary<string, TextureData> Textures = new Dictionary<string, TextureData>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Problems = new List<string>();
        }

        // An instancing material in Resources keeps the instancing variant of the shader in a build; new materials copy it.
        private Material template;
        private Mesh treeDisc;
        private Mesh treeCrown;
        private Mesh treeCross;
        private Camera targetCamera;
        private MapGroundRenderer ground;
        private OmsiMapSummary summary;
        private string installationRoot;
        private double tileSize;
        private double originX;
        private double originY;
        private int generation;
        private int loadingGeneration;
        private Task<LoadData> loading;
        private int loadingTotalKinds;
        private int loadingReadKinds;
        private LoadData pending;
        private int pendingKind;
        private bool placementsDirty;
        private IOmsiFileSource loadedSource;
        private bool terrainsReady;
        private bool wasZoomedOutForObjects;
        private readonly ConcurrentDictionary<string, string> sharedTexturePaths = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Vector2[]> allKindMiddles = new Dictionary<string, Vector2[]>(StringComparer.OrdinalIgnoreCase);

        // Kinds requested once; a kind whose files are missing is not read again and again.
        private readonly HashSet<string> requestedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool objectsVisible = true;
        private TileVisibilityWindow visibilityWindow = TileVisibilityWindow.Unlimited;
        private readonly Dictionary<long, OmsiTerrain> terrains = new Dictionary<long, OmsiTerrain>();

        // The object about to be placed, drawn under the pointer as one extra instance.
        private string previewAsset;
        private Vector2? previewPosition;
        private double previewHeading;
        private double? previewHeight;
        private readonly Matrix4x4[] previewInstance = new Matrix4x4[1];

        // Where the object about to be placed hangs when it snapped onto an attachment point, and at which world place;
        // used while the preview stands there.
        private Matrix4x4? previewFrame;
        private double previewFrameX;
        private double previewFrameY;

        // A row about to be laid along a road, drawn as extra instances where its objects would stand.
        private List<GroupPreviewObject> groupPreview;
        private string rowPreviewAsset;
        private readonly List<OmsiPlacedAttachment> rowPreview = new List<OmsiPlacedAttachment>();
        private Matrix4x4[] rowPreviewInstances = new Matrix4x4[0];
        private Matrix4x4[] rowPreviewCrossInstances = new Matrix4x4[0];

        // The first object of each row along a road by tile, with the row's ID and object: an object can hang on it
        // ([attachObj] naming the row, instance 0), as openOMSI and Omsi.exe read it.
        private Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>> rowFirsts;

        /// <summary>Where each placement's matrix lives, so a drag can move single instances.</summary>
        private readonly Dictionary<OmsiObjectRecord, Placement> instanceOf = new Dictionary<OmsiObjectRecord, Placement>();
        private readonly Dictionary<string, KindData> kinds = new Dictionary<string, KindData>(StringComparer.OrdinalIgnoreCase);

        // Kinds draw in the order they first stand on the map, whenever they were read, so faces lying on each other
        // always cover each other alike.
        private readonly List<KindData> drawOrder = new List<KindData>();
        private readonly Dictionary<string, int> mapOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int laterKinds;
        private int kindsMade;
        private readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> textureRefCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> textureBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<UnityEngine.Object> owned = new HashSet<UnityEngine.Object>();
        private Queue<KindData> evictionCandidates;
        private long totalTextureBytes;
        private float nextEvictionCheck;
        private KindData buildingKind;

        /// <summary>Raised on the main thread when the objects of a map are ready, with a short report.</summary>
        public event Action<string> Loaded;

        /// <summary>True when objects of this file are drawn with a model or, for trees, a crown.</summary>
        public bool HasModel(string assetPath)
        {
            return assetPath != null && kinds.TryGetValue(assetPath, out var kind) && kind.Mesh != null;
        }

        /// <summary>Raised when the set of kinds with a model changed, such as after reading a newly placed kind.</summary>
        public event Action ModelsChanged;

        /// <summary>True while models are read or uploaded, placements wait to be updated or a placement preview waits to be read.</summary>
        public bool IsLoading => stream != null || loading != null || pending != null || placementsDirty ||
                                 placementTask != null || missingPlacementKinds.Count > 0 || terrainRefresh != null || terrainRequests.Count > 0 ||
                                 evictionCandidates != null || materialRenewal != null ||
                                 (previewAsset != null && summary != null && !requestedKinds.Contains(previewAsset)) ||
                                 (rowPreviewAsset != null && summary != null && !requestedKinds.Contains(rowPreviewAsset));

        /// <summary>In the 3D view trees stand as crossed planes; from above they show their crown.</summary>
        public bool ThreeDimensional { get; set; }

        /// <summary>When true, only objects in visible tiles (+ 1-tile prefetch ring) are loaded instead of the entire map.</summary>
        public bool LoadVisibleOnly { get; set; } = ObjectLoadingSettings.DefaultLoadVisibleOnly;

        /// <summary>In 2D mode, objects are deferred while meters-per-pixel exceeds this threshold (0 = always load).</summary>
        public float ZoomThresholdMetersPerPixel { get; set; } = ObjectLoadingSettings.DefaultZoomThresholdMetersPerPixel;

        /// <summary>Maximum edge length in pixels for decoded object textures.</summary>
        public int MaxTextureSize { get; set; } = ObjectLoadingSettings.DefaultMaxTextureSize;

        /// <summary>Current 2D map scale in metres per pixel, updated by the shell each frame.</summary>
        public float CurrentMetersPerPixel { get; set; }

        /// <summary>True when in 2D view zoomed out past <see cref="ZoomThresholdMetersPerPixel"/>.</summary>
        public bool IsZoomedOutForObjects =>
            !ThreeDimensional &&
            ZoomThresholdMetersPerPixel > ObjectLoadingSettings.AlwaysLoadThreshold &&
            CurrentMetersPerPixel > ZoomThresholdMetersPerPixel;

        public bool ObjectsVisible
        {
            get => objectsVisible;
            set => objectsVisible = value;
        }

        /// <summary>Re-evaluates queued object kinds after user loading settings change.</summary>
        public void OnLoadingSettingsChanged()
        {
            if (summary == null)
                return;
            nextVisibleScan = 0f;
            if (!LoadVisibleOnly)
            {
                var remaining = new List<KeyValuePair<string, Vector2[]>>();
                foreach (var pair in allKindMiddles)
                    if (requestedKinds.Add(pair.Key))
                        remaining.Add(pair);
                if (remaining.Count > 0)
                    EnqueueStreamKinds(remaining);
                return;
            }
            QueueVisibleTileKinds(force: true);
        }

        /// <summary>Limits rendered and pickable object tiles to <paramref name="window"/>.</summary>
        public void SetVisibilityWindow(TileVisibilityWindow window)
        {
            if (visibilityWindow == window)
                return;
            visibilityWindow = window;
            placementRevision++;
            placementsDirty = summary != null;
            foreach (var placements in tilePlacements.Values)
                if (placements.MissingKinds.Count > 0 && window.ContainsTile(placements.Tile.X, placements.Tile.Y))
                    placements.Stale = true;
        }

        private void Awake()
        {
            template = Resources.Load<Material>("MapObjectSurface");
            if (template == null)
                Debug.LogError("MapObjectSurface.mat was not found in Resources.");
            treeDisc = CreateDisc();
            treeCrown = CreateCrown();
            treeCross = CreateCross();
        }

        /// <summary>The camera that shows the objects; the ground camera.</summary>
        public void SetCamera(Camera camera)
        {
            targetCamera = camera;
        }

        /// <summary>The ground of the same map: objects are read once its files are read and uploaded once it is built, so it shows first.</summary>
        public void SetGround(MapGroundRenderer mapGround)
        {
            ground = mapGround;
        }

        /// <summary>
        /// Reads terrain heights, object models and their textures in the background, the kinds nearest to the view first;
        /// each kind appears once it is uploaded. Terrain comes through <paramref name="source"/>, models and textures
        /// from the installation.
        /// </summary>
        public void Load(OmsiMapSummary map, IOmsiFileSource source, string installationRootPath, double mapOriginX, double mapOriginY)
        {
            Clear();
            if (map == null || source == null)
                return;

            summary = map;
            loadedSource = source;
            installationRoot = installationRootPath;
            tileSize = map.TileSizeMeters;
            originX = mapOriginX;
            originY = mapOriginY;
            terrainsReady = false;
            var tiles = new List<KeyValuePair<long, string>>();
            var kindTiles = new Dictionary<string, List<OmsiTileSummary>>(StringComparer.OrdinalIgnoreCase);
            foreach (var tile in map.Tiles)
            {
                if (!tile.IsAvailable)
                    continue;
                tiles.Add(new KeyValuePair<long, string>(TileKey(tile.X, tile.Y), tile.FileName));
                void RegisterAsset(string assetPath)
                {
                    if (string.IsNullOrWhiteSpace(assetPath))
                        return;
                    if (!kindTiles.TryGetValue(assetPath, out var standing))
                    {
                        mapOrder[assetPath] = kindTiles.Count;
                        kindTiles[assetPath] = standing = new List<OmsiTileSummary>();
                    }
                    if (standing.Count == 0 || standing[standing.Count - 1] != tile)
                        standing.Add(tile);
                }
                string previous = null;
                foreach (var item in tile.Objects)
                {
                    // Objects of one kind often follow each other; each text is looked up once in a row.
                    if (ReferenceEquals(item.AssetPath, previous))
                        continue;
                    previous = item.AssetPath;
                    RegisterAsset(item.AssetPath);
                }
                foreach (var attached in tile.AttachedObjects)
                    RegisterAsset(attached.AssetPath);
                foreach (var row in tile.SplineAttachments)
                    RegisterAsset(row.AssetPath);
            }
            foreach (var pair in kindTiles)
            {
                var middles = new Vector2[pair.Value.Count];
                for (var index = 0; index < middles.Length; index++)
                {
                    var tile = pair.Value[index];
                    middles[index] = new Vector2((float)((tile.X + 0.5) * tileSize - originX), (float)((tile.Y + 0.5) * tileSize - originY));
                }
                allKindMiddles[pair.Key] = middles;
            }
            var waiting = new List<KeyValuePair<string, Vector2[]>>();
            if (!LoadVisibleOnly)
            {
                foreach (var pair in allKindMiddles)
                    waiting.Add(pair);
                requestedKinds.UnionWith(allKindMiddles.Keys);
            }
            StartStream(tiles, waiting, source, installationRootPath);
        }

        /// <summary>
        /// Takes object edits into account: moved, added and removed objects, and rows along splines laid, deleted or
        /// moved with their roads. Kinds not loaded yet, such as a newly placed object, are read in the background.
        /// Tiles whose records did not change keep their placements; rows are laid out again when splines or rows changed.
        /// </summary>
        public void RefreshPlacements()
        {
            placementRevision++;
            recordsDirty = true;
            placementsDirty = true;
        }

        /// <summary>
        /// Refreshes spline-attached object rows only when at least one changed spline tile (or an adjacent tile) has
        /// spline attachments or laid rows; returns immediately otherwise without triggering a full-map row relayout.
        /// </summary>
        public void RefreshPlacementsForSplineTiles(IReadOnlyList<OmsiTileSummary> changedTiles)
        {
            if (changedTiles == null || rowsByTile == null || summary == null)
            {
                RefreshPlacements();
                return;
            }
            if (changedTiles.Count == 0)
                return;
            if (!HasAffectedSplineRows(changedTiles))
                return;
            RefreshPlacements();
        }

        private sealed class TerrainReadRequest
        {
            public long Key;
            public string Path;
            public IOmsiFileSource Source;
            public int Version;
        }

        private sealed class TerrainReadResult
        {
            public TerrainReadRequest Request;
            public OmsiTerrain Terrain;
            public string Problem;
            public bool Retry;
            public int? WriteCount;
        }

        private readonly Dictionary<long, int> terrainVersions = new Dictionary<long, int>();
        private readonly Dictionary<long, TerrainReadRequest> terrainRequests = new Dictionary<long, TerrainReadRequest>();
        private Task<TerrainReadResult[]> terrainRefresh;

        /// <summary>Reads updated terrain asynchronously for callers without a ground renderer.</summary>
        public void RefreshTerrain(IEnumerable<OmsiTileSummary> tiles, IOmsiFileSource source)
        {
            if (tiles == null || source == null || summary == null)
                return;
            foreach (var tile in tiles)
            {
                var key = TileKey(tile.X, tile.Y);
                terrainVersions.TryGetValue(key, out var version);
                terrainVersions[key] = ++version;
                terrainRequests[key] = new TerrainReadRequest
                {
                    Key = key, Path = OmsiRelativePath.Normalize(tile.FileName) + ".terrain", Source = source, Version = version
                };
            }
        }

        /// <summary>Accepts the ground renderer's parsed terrain on the main thread, avoiding another disk read.</summary>
        public void ApplyParsedTerrain(IReadOnlyDictionary<long, OmsiTerrain> terrains)
        {
            if (terrains == null || summary == null)
                return;
            foreach (var pair in terrains)
            {
                terrainVersions.TryGetValue(pair.Key, out var version);
                terrainVersions[pair.Key] = version + 1;
                terrainRequests.Remove(pair.Key);
                if (pair.Value != null)
                    this.terrains[pair.Key] = pair.Value;
                else
                    this.terrains.Remove(pair.Key);
                changedGround.Add(pair.Key);
            }
            placementRevision++;
            placementsDirty = true;
        }

        private void UpdateTerrainRefresh()
        {
            if (terrainRefresh != null && terrainRefresh.IsCompleted)
            {
                var task = terrainRefresh;
                terrainRefresh = null;
                if (task.IsFaulted)
                    Debug.LogException(task.Exception);
                else
                {
                    var updated = new Dictionary<long, OmsiTerrain>();
                    foreach (var result in task.Result)
                    {
                        var request = result.Request;
                        if (!terrainVersions.TryGetValue(request.Key, out var version) || version != request.Version)
                            continue;
                        var workspace = request.Source as OmsiMapWorkspace;
                        if (result.Retry || (workspace != null && workspace.WriteCount != result.WriteCount))
                        {
                            terrainRequests[request.Key] = request;
                            continue;
                        }
                        if (result.Problem != null)
                            Debug.LogWarning(result.Problem);
                        else
                            updated[request.Key] = result.Terrain;
                    }
                    if (updated.Count > 0)
                        ApplyParsedTerrain(updated);
                }
            }
            if (terrainRefresh != null || terrainRequests.Count == 0)
                return;
            var requests = new List<TerrainReadRequest>(terrainRequests.Values).ToArray();
            terrainRequests.Clear();
            terrainRefresh = Task.Run(() =>
            {
                var results = new TerrainReadResult[requests.Length];
                Parallel.For(0, requests.Length, index =>
                {
                    var request = requests[index];
                    var result = results[index] = new TerrainReadResult { Request = request };
                    var workspace = request.Source as OmsiMapWorkspace;
                    var writes = result.WriteCount = workspace?.WriteCount;
                    try
                    {
                        if (request.Source.FileExists(request.Path))
                        {
                            result.Terrain = OmsiTerrain.Parse(request.Source.ReadAllBytes(request.Path));
                            result.Terrain.TryGetRange(out _, out _);
                        }
                    }
                    catch (Exception exception) when (exception is IOException || exception is InvalidDataException || exception is UnauthorizedAccessException)
                    {
                        result.Problem = request.Path + ": " + exception.Message;
                    }
                    result.Retry = workspace != null && workspace.WriteCount != writes;
                });
                return results;
            });
        }

        public void Clear()
        {
            generation++;
            StopStream();
            loading = null;
            loadingTotalKinds = 0;
            loadingReadKinds = 0;
            pending = null;
            pendingKind = 0;
            summary = null;
            loadedSource = null;
            terrainsReady = false;
            wasZoomedOutForObjects = false;
            nextVisibleScan = 0f;
            sharedTexturePaths.Clear();
            allKindMiddles.Clear();
            requestedKinds.Clear();
            terrains.Clear();
            terrainVersions.Clear();
            terrainRequests.Clear();
            terrainRefresh = null;
            ClearPlacements();
            kinds.Clear();
            drawOrder.Clear();
            mapOrder.Clear();
            laterKinds = 0;
            kindsMade = 0;
            textures.Clear();
            textureRefCounts.Clear();
            textureBytes.Clear();
            totalTextureBytes = 0;
            buildingKind = null;
            evictionCandidates = null;
            materialRenewal = null;
            foreach (var item in owned)
                Destroy(item);
            owned.Clear();
        }

        private static long TileKey(int x, int y)
        {
            return ((long)x << 32) ^ (uint)y;
        }

        private void Update()
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsUpdate))
            {
                UpdateTerrainRefresh();
                if (materialRenewal != null)
                    ContinueMaterialRenewal();
                if (placementTask != null)
                    UpdatePlacements();
                if (loading != null && loading.IsCompleted)
                {
                    var task = loading;
                    loading = null;
                    if (loadingGeneration != generation)
                        return;
                    if (task.IsFaulted)
                    {
                        Debug.LogException(task.Exception);
                        Loaded?.Invoke(Loc.T("world.objects.failed", ("reason", task.Exception?.GetBaseException().Message ?? string.Empty)));
                        return;
                    }
                    pending = task.Result;
                    pendingKind = 0;
                }

                if (pending != null)
                    ContinueUpload();
                if (stream != null)
                    ContinueStream();

                var zoomedOut = IsZoomedOutForObjects;
                if (wasZoomedOutForObjects && !zoomedOut)
                    nextVisibleScan = 0f;
                wasZoomedOutForObjects = zoomedOut;
                if (LoadVisibleOnly && summary != null && terrainsReady && objectsVisible && !zoomedOut)
                    QueueVisibleTileKinds();

                LoadMissingPlacementKinds();

                // A placement or row preview of a kind the map does not use yet; read like a newly placed kind.
                var previewed = previewAsset != null && !requestedKinds.Contains(previewAsset) ? previewAsset : rowPreviewAsset;
                if (previewed != null && loading == null && pending == null && summary != null && requestedKinds.Add(previewed))
                {
                    var missing = new List<string> { previewed };
                    var root = installationRoot;
                    var maxTex = ObjectLoadingSettings.NormalizeMaxTextureSize(MaxTextureSize);
                    loadingGeneration = generation;
                    loadingTotalKinds = 1;
                    loadingReadKinds = 0;
                    loading = Task.Run(() =>
                    {
                        var data = new LoadData();
                        ReadKinds(missing, root, data, maxTex, sharedTexturePaths, () => Interlocked.Increment(ref loadingReadKinds));
                        return data;
                    });
                }

                if (placementsDirty && placementTask == null && pending == null && loading == null && summary != null && (stream == null || stream.TerrainsTaken))
                {
                    placementsDirty = false;
                    var started = Time.realtimeSinceStartup;
                    UpdatePlacements();
                    lastPlacementSeconds = Time.realtimeSinceStartup - started;
                }
                if (stream == null && loading == null && pending == null && materialRenewal == null && placementTask == null && (evictionCandidates != null || (totalTextureBytes > MaximumObjectTextureBytes && Time.unscaledTime >= nextEvictionCheck)))
                {
                    if (evictionCandidates == null)
                        nextEvictionCheck = Time.unscaledTime + EvictionIntervalSeconds;
                    EvictUnusedKinds();
                }
                using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsPreviewUpdate))
                    UpdatePreviews();
            }
        }

        private void LateUpdate()
        {
            if (!objectsVisible || targetCamera == null || !targetCamera.enabled)
                return;
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsLateUpdate))
            {
                if (!IsZoomedOutForObjects)
                {
                    UpdateVisibility();
                    foreach (var kind in drawOrder)
                    {
                        if (kind.Mesh == null)
                            continue;
                        if (kind.Dirty)
                            Gather(kind);
                        if (kind.InstanceCount > 0 || IsActivelyPreviewed(kind.AssetPath))
                            kind.LastUsedTime = Time.unscaledTime;
                        if (kind.InstanceCount > 0)
                            DrawKind(kind, kind.Instances, kind.CrossInstances, kind.InstanceCount);
                    }
                }

                if (previewAsset != null && previewPosition.HasValue && kinds.TryGetValue(previewAsset, out var preview) && preview.Mesh != null)
                {
                    // Stands where placing puts it: on the terrain, upright; an absolute height is set to the terrain there.
                    var position = previewPosition.Value;
                    var ground = previewHeight ?? GroundAt(position.x + originX, position.y + originY);
                    var frame = Matrix4x4.TRS(new Vector3(position.x, (float)ground, position.y),
                        Orientation(previewHeading, 0.0, 0.0), Vector3.one);
                    if (previewFrame.HasValue && Math.Abs(position.x + originX - previewFrameX) < 0.01 && Math.Abs(position.y + originY - previewFrameY) < 0.01)
                        frame = previewFrame.Value;
                    var crossed = ThreeDimensional && preview.CrossMaterial != null;
                    previewInstance[0] = crossed ? CrossMatrix(preview.Model, frame) : InstanceMatrix(preview.Model, frame);
                    DrawKind(preview, previewInstance, previewInstance, 1);
                }
                DrawRowPreview();
                DrawGroupPreview();
            }
        }

        /// <summary>
        /// Draws the objects of a group about to be put down, each in its own model where its place would be: on the terrain, or for an
        /// object of absolute height as far above it as the original stood above its ground.
        /// </summary>
        private void DrawGroupPreview()
        {
            if (groupPreview == null)
                return;
            foreach (var item in groupPreview)
            {
                if (!kinds.TryGetValue(item.Asset, out var kind) || kind.Mesh == null)
                    continue;
                var worldX = item.MapPosition.x + originX;
                var worldY = item.MapPosition.y + originY;
                var ground = GroundAt(worldX, worldY);
                var height = kind.Model.HasAbsoluteHeight ? item.Height + (ground - (item.SourceGround ?? ground)) : ground + item.Height;
                var frame = Matrix4x4.TRS(new Vector3(item.MapPosition.x, (float)height, item.MapPosition.y),
                    Orientation(item.HeadingDegrees, item.PitchDegrees, item.BankDegrees), Vector3.one);
                var crossed = ThreeDimensional && kind.CrossMaterial != null;
                previewInstance[0] = crossed ? CrossMatrix(kind.Model, frame) : InstanceMatrix(kind.Model, frame);
                DrawKind(kind, previewInstance, previewInstance, 1);
            }
        }

        /// <summary>Draws the row about to be laid where its objects would stand, as rows along splines are drawn.</summary>
        private void DrawRowPreview()
        {
            if (rowPreviewAsset == null || rowPreview.Count == 0 || !kinds.TryGetValue(rowPreviewAsset, out var kind) || kind.Mesh == null)
                return;
            if (rowPreviewInstances.Length < rowPreview.Count)
            {
                rowPreviewInstances = new Matrix4x4[rowPreview.Count];
                rowPreviewCrossInstances = new Matrix4x4[rowPreview.Count];
            }
            for (var index = 0; index < rowPreview.Count; index++)
            {
                var placed = rowPreview[index];
                var position = new Vector3((float)(placed.WorldX - originX), (float)placed.Height, (float)(placed.WorldY - originY));
                var frame = Matrix4x4.TRS(position, RowOrientation(placed), Vector3.one);
                rowPreviewInstances[index] = InstanceMatrix(kind.Model, frame);
                if (kind.CrossMaterial != null)
                    rowPreviewCrossInstances[index] = CrossMatrix(kind.Model, frame);
            }
            DrawKind(kind, rowPreviewInstances, rowPreviewCrossInstances, rowPreview.Count);
        }

        /// <summary>Draws instances of a kind: its model, or in 3D a tree's crossed planes, then blended materials.</summary>
        private void DrawKind(KindData kind, Matrix4x4[] instances, Matrix4x4[] crossInstances, int count)
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsDrawInstanced))
            {
                var crossed = ThreeDimensional && kind.CrossMaterial != null;
                var mesh = crossed ? treeCross : kind.Mesh;
                var drawn = crossed ? crossInstances : instances;
                Draw(mesh, crossed ? kind.CrossMaterials : kind.Materials, drawn, count);
                if (!crossed && kind.BlendedMaterials != null)
                    Draw(mesh, kind.BlendedMaterials, drawn, count);
            }
        }

        /// <summary>Draws the first instances with one material per submesh; null materials are left out.</summary>
        private void Draw(Mesh mesh, Material[] materials, Matrix4x4[] instances, int count)
        {
            for (var submesh = 0; submesh < materials.Length; submesh++)
            {
                var material = materials[submesh];
                if (material == null)
                    continue;
                var parameters = new RenderParams(material)
                {
                    camera = targetCamera,
                    layer = MapGroundRenderer.GroundLayer,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    // The instances spread over the whole map; a box around all of it keeps them from being culled.
                    worldBounds = new Bounds(Vector3.zero, new Vector3(1e6f, 1e5f, 1e6f))
                };
                for (var start = 0; start < count; start += InstancesPerCall)
                    Graphics.RenderMeshInstanced(parameters, mesh, submesh, instances, Math.Min(InstancesPerCall, count - start), start);
            }
        }

        private static void ReadKinds(List<string> assetPaths, string installationRoot, LoadData data,
            int maximumTextureSize = MaximumTextureSize, ConcurrentDictionary<string, string> sharedPaths = null, Action onKindRead = null)
        {
            if (assetPaths.Count <= 1)
            {
                var catalog = new OmsiObjectModelCatalog(installationRoot, sharedPaths);
                foreach (var assetPath in assetPaths)
                {
                    var kind = ReadKind(catalog, assetPath, path => ReadTexture(installationRoot, path, data, maximumTextureSize));
                    if (kind != null)
                        data.Kinds.Add(kind);
                    onKindRead?.Invoke();
                }
                data.Problems.AddRange(catalog.Problems);
                return;
            }

            var sharedTextures = new ConcurrentDictionary<string, Lazy<TextureData>>(StringComparer.OrdinalIgnoreCase);
            var localProblems = new ConcurrentBag<string>();
            var kindsBag = new ConcurrentBag<KindData>();
            var textureCache = sharedPaths ?? new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            Parallel.ForEach(
                assetPaths,
                new ParallelOptions { MaxDegreeOfParallelism = ReadWorkerCount() },
                () => new OmsiObjectModelCatalog(installationRoot, textureCache),
                (assetPath, _, catalog) =>
                {
                    var kind = ReadKind(catalog, assetPath, relativePath => sharedTextures.GetOrAdd(relativePath, key => new Lazy<TextureData>(() =>
                    {
                        var texture = ReadTextureFile(installationRoot, key, out var problem, maximumTextureSize);
                        if (texture.Encoded != null)
                        {
                            texture.Prepared = ObjectTexturePreparation.TryDecode(texture.Encoded, maximumTextureSize);
                            if (texture.Prepared != null)
                                texture.Encoded = null;
                        }
                        if (problem != null)
                            localProblems.Add(problem);
                        return texture;
                    })).Value);
                    if (kind != null)
                        kindsBag.Add(kind);
                    onKindRead?.Invoke();
                    return catalog;
                },
                catalog =>
                {
                    foreach (var problem in catalog.Problems)
                        localProblems.Add(problem);
                });

            foreach (var kind in kindsBag)
                data.Kinds.Add(kind);
            foreach (var pair in sharedTextures)
                if (pair.Value.IsValueCreated)
                    data.Textures[pair.Key] = pair.Value.Value;
            foreach (var problem in localProblems)
                data.Problems.Add(problem);
        }

        /// <summary>A kind with its model and what its tree texture tells, or null without a model; its textures come from <paramref name="texture"/>.</summary>
        private static KindData ReadKind(OmsiObjectModelCatalog catalog, string assetPath, Func<string, TextureData> texture)
        {
            var model = catalog.Get(assetPath);
            if (model == null)
                return null;
            var kind = new KindData { AssetPath = assetPath, Model = model };
            if (model.IsTree)
            {
                var tree = model.TreeTexturePath != null ? texture(model.TreeTexturePath) : null;
                GetTreeStats(tree, out var treeColour, out var crownArea);
                kind.TreeColour = treeColour;
                kind.CrownArea = crownArea;
                kind.TreeTexturePath = model.TreeTexturePath;
                return kind;
            }
            kind.Vertices = new Vector3[model.VertexCount];
            kind.Normals = new Vector3[model.VertexCount];
            kind.Uvs = new Vector2[model.VertexCount];
            for (var index = 0; index < model.VertexCount; index++)
            {
                var vertex = new Vector3(model.Positions[index * 3], model.Positions[index * 3 + 1], model.Positions[index * 3 + 2]);
                kind.Vertices[index] = vertex;
                kind.Normals[index] = new Vector3(model.Normals[index * 3], model.Normals[index * 3 + 1], model.Normals[index * 3 + 2]);
                kind.Uvs[index] = new Vector2(model.Uvs[index * 2], model.Uvs[index * 2 + 1]);
                if (index == 0)
                    kind.MeshBounds = new Bounds(vertex, Vector3.zero);
                else
                    kind.MeshBounds.Encapsulate(vertex);
            }
            kind.Extent = kind.MeshBounds;
            for (var index = 0; index < model.Materials.Count; index++)
            {
                if (model.Triangles[index].Count == 0)
                    continue;
                var material = model.Materials[index];
                if (material.HasGeneratedTexture)
                    continue;
                if (material.TexturePath != null)
                    texture(material.TexturePath);
                if (material.TransparencyTexturePath != null)
                    texture(material.TransparencyTexturePath);
            }
            return kind;
        }

        private static void GetTreeStats(TextureData data, out Color colour, out Vector4? crown)
        {
            if (data == null)
            {
                colour = AverageOpaqueColour(null);
                crown = null;
                return;
            }
            lock (data)
            {
                if (!data.TreeStatsReady)
                {
                    data.TreeColour = AverageOpaqueColour(data.Image);
                    data.CrownArea = CrownArea(data.Image);
                    data.TreeStatsReady = true;
                }
                colour = data.TreeColour;
                crown = data.CrownArea;
            }
        }

        private static TextureData ReadTexture(string installationRoot, string relativePath, LoadData data,
            int maximumTextureSize = MaximumTextureSize)
        {
            if (relativePath == null)
                return null;
            if (data.Textures.TryGetValue(relativePath, out var existing))
                return existing;

            var texture = ReadTextureFile(installationRoot, relativePath, out var problem, maximumTextureSize);
            if (texture.Encoded != null)
            {
                texture.Prepared = ObjectTexturePreparation.TryDecode(texture.Encoded, maximumTextureSize);
                if (texture.Prepared != null)
                    texture.Encoded = null;
            }
            if (problem != null)
                data.Problems.Add(problem);
            data.Textures[relativePath] = texture;
            return texture;
        }

        /// <summary>A texture as it goes to the graphics card; empty with a problem when the file cannot be read.</summary>
        private static TextureData ReadTextureFile(string installationRoot, string relativePath, out string problem,
            int maximumTextureSize = MaximumTextureSize)
        {
            problem = null;
            var texture = new TextureData();
            try
            {
                var bytes = File.ReadAllBytes(OmsiRelativePath.Resolve(installationRoot, relativePath));
                // DXT1 and DXT5 go to the graphics card as they are; DXT3 has no engine format and is decoded.
                if (OmsiImageReader.TryReadCompressed(bytes, maximumTextureSize, out var compressed) && compressed.Format != OmsiBlockFormat.Dxt3 &&
                    compressed.Width % 4 == 0 && compressed.Height % 4 == 0)
                    texture.Compressed = compressed;
                else if (OmsiImageReader.TryDecode(bytes, maximumTextureSize, out var image))
                {
                    texture.Image = image;
                    PrepareImage(texture);
                }
                else
                    texture.Encoded = bytes;
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidDataException ||
                                              exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                problem = relativePath + ": " + exception.Message;
            }
            return texture;
        }

        /// <summary>
        /// The crown of a side-view tree texture: the upper 70 % of the opaque texels, below them the trunk. Returned as
        /// the rectangle around the crown in texture coordinates with v from the top, so the round crown mesh shows the
        /// crown and never reaches past the image into the trunk; null without an alpha channel.
        /// </summary>
        private static Vector4? CrownArea(OmsiImage image)
        {
            if (image == null || image.Channels != 4)
                return null;
            int top = -1, bottom = -1;
            for (var row = 0; row < image.Height; row++)
            {
                for (var column = 0; column < image.Width; column++)
                {
                    if (image.Pixels[(row * image.Width + column) * 4 + 3] < 128)
                        continue;
                    if (top < 0)
                        top = row;
                    bottom = row;
                    break;
                }
            }
            if (top < 0)
                return null;

            var crownBottom = top + (int)((bottom - top) * 0.7);
            int left = image.Width, right = -1;
            for (var row = top; row <= crownBottom; row++)
                for (var column = 0; column < image.Width; column++)
                    if (image.Pixels[(row * image.Width + column) * 4 + 3] >= 128)
                    {
                        left = Math.Min(left, column);
                        right = Math.Max(right, column);
                    }
            if (right < left)
                return null;

            return new Vector4((float)left / image.Width, (float)top / image.Height,
                (float)(right - left + 1) / image.Width, (float)(crownBottom - top + 1) / image.Height);
        }

        /// <summary>The mean colour of the texels that are not transparent, darkened a little like a crown in shade.</summary>
        private static Color AverageOpaqueColour(OmsiImage image)
        {
            if (image == null || image.Channels != 4)
                return new Color(0.3f, 0.45f, 0.25f, 1f);
            double red = 0, green = 0, blue = 0, count = 0;
            for (var index = 0; index < image.Pixels.Length; index += 4)
            {
                if (image.Pixels[index + 3] < 128)
                    continue;
                red += image.Pixels[index];
                green += image.Pixels[index + 1];
                blue += image.Pixels[index + 2];
                count++;
            }
            if (count == 0)
                return new Color(0.3f, 0.45f, 0.25f, 1f);
            return new Color((float)(red / count / 255 * 0.85), (float)(green / count / 255 * 0.85), (float)(blue / count / 255 * 0.85), 1f);
        }

        private void ContinueUpload()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var didWork = false;
            while (pendingKind < pending.Kinds.Count)
            {
                if (didWork && watch.Elapsed.TotalMilliseconds >= UploadBudgetMilliseconds)
                    break;
                var kind = pending.Kinds[pendingKind];
                if (!WarmKindTextures(kind, watch, ref didWork))
                    break;
                if (didWork && watch.Elapsed.TotalMilliseconds >= UploadBudgetMilliseconds)
                    break;
                BuildKind(kind);
                AddKind(kind);
                didWork = true;
                pendingKind++;
            }
            if (pendingKind < pending.Kinds.Count)
                return;

            var data = pending;
            pending = null;
            placementsDirty = true;
            NotifyModelsChanged();
            if (data.Problems.Count > 0)
                Debug.LogWarning("Object models: " + data.Problems.Count + " problem(s)\n" + string.Join("\n", data.Problems));
        }

        /// <summary>
        /// Uploads uncached textures for <paramref name="kind"/> one at a time within the frame budget so a kind with
        /// many textures does not overrun the frame. Returns true once every texture <see cref="BuildKind"/> needs is resident.
        /// </summary>
        private bool WarmKindTextures(KindData kind, System.Diagnostics.Stopwatch watch, ref bool didWork)
        {
            if (template == null || kind?.Model == null)
                return true;
            var model = kind.Model;
            if (model.IsTree)
            {
                if (!kind.CrownArea.HasValue)
                {
                    if (kind.TreeTexturePath != null)
                        ReleaseStreamTexture(kind.TreeTexturePath);
                    return true;
                }
                return WarmTexture(kind.TreeTexturePath, watch, ref didWork);
            }
            if (model.VertexCount == 0)
                return true;
            for (var index = 0; index < model.Materials.Count; index++)
            {
                if (model.Triangles[index].Count == 0)
                    continue;
                var source = model.Materials[index];
                if (source.HasGeneratedTexture)
                    continue;
                if (!WarmTexture(source.TexturePath, watch, ref didWork))
                    return false;
                if (!WarmTexture(source.TransparencyTexturePath, watch, ref didWork))
                    return false;
            }
            return true;
        }

        private bool WarmTexture(string relativePath, System.Diagnostics.Stopwatch watch, ref bool didWork)
        {
            if (relativePath == null)
                return true;
            if (textures.ContainsKey(relativePath))
            {
                ReleaseStreamTexture(relativePath);
                return true;
            }
            if (didWork && watch.Elapsed.TotalMilliseconds >= UploadBudgetMilliseconds)
                return false;
            TextureFor(relativePath);
            didWork = true;
            return true;
        }

        /// <summary>Takes an uploaded kind into <see cref="kinds"/> and <see cref="drawOrder"/>; tiles waiting for it are built again.</summary>
        private void AddKind(KindData kind)
        {
            if (kinds.TryGetValue(kind.AssetPath, out var replaced))
                drawOrder.Remove(replaced);
            kinds[kind.AssetPath] = kind;
            kind.Rank = mapOrder.TryGetValue(kind.AssetPath, out var rank) ? rank : mapOrder.Count + laterKinds++;
            kind.MadeAs = ++kindsMade;
            int low = 0, high = drawOrder.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (drawOrder[middle].Rank <= kind.Rank)
                    low = middle + 1;
                else
                    high = middle;
            }
            drawOrder.Insert(low, kind);
            addedKinds.Add(kind.AssetPath);
        }

        private void NotifyModelsChanged()
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsModelFlags))
                ModelsChanged?.Invoke();
        }

        private void BuildKind(KindData kind)
        {
            using var scope = PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsBuildKind);
            if (template == null)
                return;
            buildingKind = transientData == null ? kind : null;
            try
            {
                var model = kind.Model;
                if (model.IsTree)
                {
                    if (kind.CrownArea.HasValue)
                    {
                        // The crown of the texture on a dome, cut out where the leaves are transparent.
                        kind.Mesh = treeCrown;
                        var crown = NewMaterial(TextureFor(kind.TreeTexturePath), Color.white, 0.5f, false);
                        crown.SetVector("_UvRect", kind.CrownArea.Value);
                        crown.SetFloat("_Cull", (float)CullMode.Off);
                        kind.Materials = new[] { crown };
                        // The planes are seen from both sides.
                        kind.CrossMaterial = NewMaterial(TextureFor(kind.TreeTexturePath), Color.white, 0.5f, false);
                        kind.CrossMaterial.SetFloat("_Cull", (float)CullMode.Off);
                        kind.CrossMaterials = new[] { kind.CrossMaterial };
                        kind.HasCrossInstances = true;
                    }
                    else
                    {
                        kind.Mesh = treeDisc;
                        kind.Materials = new[] { NewMaterial(Texture2D.whiteTexture, kind.TreeColour, 0f, false) };
                        kind.Materials[0].SetFloat("_Cull", (float)CullMode.Off);
                    }
                    return;
                }
                if (model.VertexCount == 0)
                    return;

                var mesh = new Mesh { name = kind.AssetPath };
                if (model.VertexCount > 65000)
                    mesh.indexFormat = IndexFormat.UInt32;
                mesh.vertices = kind.Vertices;
                mesh.normals = kind.Normals;
                mesh.uv = kind.Uvs;
                mesh.bounds = kind.MeshBounds;
                kind.Vertices = null;
                kind.Normals = null;
                kind.Uvs = null;
                mesh.subMeshCount = model.Materials.Count;
                kind.Materials = new Material[model.Materials.Count];
                for (var index = 0; index < model.Materials.Count; index++)
                {
                    mesh.SetTriangles(model.Triangles[index], index, false);
                    if (model.Triangles[index].Count == 0)
                        continue;
                    var source = model.Materials[index];
                    if (source.HasGeneratedTexture)
                    {
                        // Without its script the text is empty: see-through where the material blends or cuts.
                        if (source.AlphaMode == 0)
                            kind.Materials[index] = NewMaterial(Texture2D.whiteTexture, EmptyDisplayColour, 0f, false);
                        continue;
                    }

                    var colour = new Color(source.Red, source.Green, source.Blue, source.Alpha);
                    if (!source.IsTransparent)
                    {
                        kind.Materials[index] = NewMaterial(TextureFor(source.TexturePath), colour, source.AlphaMode == 1 ? 0.5f : 0f, false);
                        SetTransparencyTexture(kind.Materials[index], source);
                        continue;
                    }

                    // Mostly opaque materials such as a bus shelter with glass panes must hide what lies behind them, so
                    // their opaque texels write depth; only the rest blends. Plain glass has no opaque texels.
                    if (source.Alpha >= OpaqueAlpha)
                    {
                        kind.Materials[index] = NewMaterial(TextureFor(source.TexturePath), colour, OpaqueAlpha, false);
                        SetTransparencyTexture(kind.Materials[index], source);
                    }
                    kind.BlendedMaterials = kind.BlendedMaterials ?? new Material[model.Materials.Count];
                    kind.BlendedMaterials[index] = NewMaterial(TextureFor(source.TexturePath), colour, 0f, true);
                    kind.BlendedMaterials[index].SetFloat("_CutAbove", OpaqueAlpha);
                    SetTransparencyTexture(kind.BlendedMaterials[index], source);
                }
                Own(mesh);
                buildingKind?.Resources.Add(mesh);
                kind.Mesh = mesh;
                if (OmsiGeneratedJunction.IsMadeHere(kind.AssetPath))
                {
                    // Road pieces and junctions made here join unlit splines, so they are drawn without sun shading; a material
                    // property rather than a keyword keeps the shader variant the player build keeps.
                    SetFlat(kind.Materials);
                    SetFlat(kind.BlendedMaterials);
                }
            }
            finally
            {
                buildingKind = null;
            }
        }

        private static void SetFlat(Material[] materials)
        {
            if (materials == null)
                return;
            foreach (var material in materials)
            {
                if (material != null)
                    material.SetFloat("_SunShading", 0f);
            }
        }

        /// <summary>With [matl_transmap] the opacity comes from that texture's alpha.</summary>
        private void SetTransparencyTexture(Material material, OmsiModelMaterial source)
        {
            if (source.TransparencyTexturePath == null)
                return;
            material.SetTexture("_AlphaTex", TextureFor(source.TransparencyTexturePath));
            material.SetFloat("_UseAlphaTex", 1f);
        }

        /// <param name="blended">See-through: blended over what lies behind, after all opaque objects, without depth.</param>
        private Material NewMaterial(Texture texture, Color colour, float cutoff, bool blended)
        {
            var material = new Material(template) { enableInstancing = true, renderQueue = blended ? TransparentObjectQueue : ObjectQueue };
            material.SetTexture("_MainTex", texture);
            material.SetColor("_Color", colour);
            material.SetFloat("_Cutoff", cutoff);
            if (blended)
            {
                material.SetFloat("_SourceBlend", (float)BlendMode.SrcAlpha);
                material.SetFloat("_DestinationBlend", (float)BlendMode.OneMinusSrcAlpha);
                material.SetFloat("_DepthWrite", 0f);
                material.SetFloat("_Blended", 1f);
            }
            Own(material);
            buildingKind?.Resources.Add(material);
            return material;
        }

        /// <summary>
        /// Uploads a texture once. Direct3D counts v from the top of the image and Unity stores the bottom row first, so
        /// rows are uploaded in file order and the meshes keep their texture coordinates.
        /// </summary>
        private Texture TextureFor(string relativePath)
        {
            if (relativePath == null)
                return Texture2D.whiteTexture;
            if (textures.TryGetValue(relativePath, out var existing))
            {
                if (transientData == null)
                    ReleaseStreamTexture(relativePath);
                RegisterKindTexture(relativePath);
                return existing;
            }
            TextureData data = null;
            var fromStream = false;
            if (transientData != null)
                transientData.Textures.TryGetValue(relativePath, out data);
            else if (pending == null || !pending.Textures.TryGetValue(relativePath, out data))
            {
                data = StreamTexture(relativePath);
                fromStream = data != null;
            }
            if (data == null)
                return Texture2D.whiteTexture;

            Texture2D texture = null;
            lock (data)
            {
                if (data.Compressed != null)
                {
                    using var scope = PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsTextureDds);
                    var compressed = data.Compressed;
                    texture = new Texture2D(compressed.Width, compressed.Height,
                        compressed.Format == OmsiBlockFormat.Dxt1 ? TextureFormat.DXT1 : TextureFormat.DXT5, compressed.LevelCount, false);
                    for (var level = 0; level < compressed.LevelCount; level++)
                        texture.SetPixelData(compressed.Data, level, compressed.LevelOffset(level));
                    texture.Apply(false, true);
                }
                else if (data.Image != null)
                {
                    using var scope = PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsTextureImage);
                    texture = UploadImage(data);
                }
                else if (data.Prepared != null)
                {
                    using var scope = PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsTexturePrepared);
                    var image = data.Prepared;
                    var format = image.Comp == StbImageSharp.ColorComponents.RedGreenBlue ? TextureFormat.RGB24 : TextureFormat.RGBA32;
                    texture = new Texture2D(image.Width, image.Height, format, true);
                    texture.SetPixelData(image.Data, 0);
                    texture.Apply(true, false);
                    if (ShouldCompressTexture(texture))
                        CompressObjectTexture(texture);
                    texture.Apply(false, true);
                    data.Prepared = null;
                    if (fromStream)
                        stream?.ReleaseTextureBytes(image.Data.Length);
                }
                else if (data.Encoded != null)
                {
                    using var scope = PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsTextureEncoded);
                    texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                    if (texture.LoadImage(data.Encoded, false))
                    {
                        var sourceWidth = texture.width;
                        var sourceHeight = texture.height;
                        var pixels = texture.GetPixels32();
                        var targetWidth = sourceWidth;
                        var targetHeight = sourceHeight;
                        var shift = 0;
                        var maxEdge = ObjectLoadingSettings.NormalizeMaxTextureSize(MaxTextureSize);
                        while ((targetWidth > maxEdge || targetHeight > maxEdge) && targetWidth > 1 && targetHeight > 1)
                        {
                            targetWidth >>= 1;
                            targetHeight >>= 1;
                            shift++;
                        }
                        if (shift > 0)
                        {
                            // Downscale and flip vertically in one pass so oversized fallbacks never compress at 4K/8K.
                            var step = 1 << shift;
                            var count = step * step;
                            var halfCount = count / 2;
                            var reduced = new Color32[targetWidth * targetHeight];
                            for (var y = 0; y < targetHeight; y++)
                            {
                                var sourceStartY = (targetHeight - 1 - y) * step;
                                for (var x = 0; x < targetWidth; x++)
                                {
                                    var sourceStartX = x * step;
                                    int r = 0, g = 0, b = 0, a = 0;
                                    for (var dy = 0; dy < step; dy++)
                                    {
                                        var rowBase = (sourceStartY + dy) * sourceWidth + sourceStartX;
                                        for (var dx = 0; dx < step; dx++)
                                        {
                                            var pixel = pixels[rowBase + dx];
                                            r += pixel.r;
                                            g += pixel.g;
                                            b += pixel.b;
                                            a += pixel.a;
                                        }
                                    }
                                    reduced[y * targetWidth + x] = new Color32(
                                        (byte)((r + halfCount) / count),
                                        (byte)((g + halfCount) / count),
                                        (byte)((b + halfCount) / count),
                                        (byte)((a + halfCount) / count));
                                }
                            }
                            Destroy(texture);
                            texture = new Texture2D(targetWidth, targetHeight, TextureFormat.RGBA32, true);
                            texture.SetPixels32(reduced);
                        }
                        else
                        {
                            // LoadImage stores the image upright for Unity; turn it over to match the Direct3D coordinates.
                            var flipped = new Color32[pixels.Length];
                            for (var row = 0; row < sourceHeight; row++)
                                Array.Copy(pixels, row * sourceWidth, flipped, (sourceHeight - 1 - row) * sourceWidth, sourceWidth);
                            texture.SetPixels32(flipped);
                        }
                        texture.Apply(true, false);
                        if (ShouldCompressTexture(texture))
                            CompressObjectTexture(texture);
                        texture.Apply(false, true);
                    }
                    else
                    {
                        Destroy(texture);
                        texture = null;
                    }
                }
                if (transientData == null)
                {
                    data.Compressed = null;
                    data.Image = null;
                    data.Encoded = null;
                    data.Prepared = null;
                    data.UploadPixels = null;
                }
            }
            if (texture == null)
                return Texture2D.whiteTexture;

            texture.wrapMode = TextureWrapMode.Repeat;
            texture.filterMode = FilterMode.Trilinear;
            texture.anisoLevel = 4;
            Own(texture);
            textures[relativePath] = texture;
            if (transientData != null)
                transientTextures.Add(relativePath);
            else
            {
                var bytes = EstimateTextureBytes(texture);
                textureBytes[relativePath] = bytes;
                totalTextureBytes += bytes;
                RegisterKindTexture(relativePath);
            }
            return texture;
        }

        private void RegisterKindTexture(string relativePath)
        {
            if (buildingKind == null || relativePath == null)
                return;
            if (buildingKind.TexturePaths.Add(relativePath))
            {
                textureRefCounts.TryGetValue(relativePath, out var count);
                textureRefCounts[relativePath] = count + 1;
            }
        }

        private static long EstimateTextureBytes(Texture2D texture)
        {
            if (texture == null)
                return 0;
            var pixels = (long)texture.width * texture.height;
            double bytesPerPixel;
            switch (texture.format)
            {
                case TextureFormat.DXT1:
                case TextureFormat.DXT1Crunched:
                    bytesPerPixel = 0.5;
                    break;
                case TextureFormat.DXT5:
                case TextureFormat.DXT5Crunched:
                    bytesPerPixel = 1.0;
                    break;
                case TextureFormat.RGB24:
                    bytesPerPixel = 3.0;
                    break;
                case TextureFormat.R8:
                    bytesPerPixel = 1.0;
                    break;
                default:
                    bytesPerPixel = 4.0;
                    break;
            }
            var baseBytes = (long)(pixels * bytesPerPixel);
            return texture.mipmapCount > 1 ? (baseBytes * 4) / 3 : baseBytes;
        }

        private bool IsActivelyPreviewed(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return false;
            if (string.Equals(previewAsset, assetPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rowPreviewAsset, assetPath, StringComparison.OrdinalIgnoreCase))
                return true;
            if (groupPreview != null)
                foreach (var item in groupPreview)
                    if (string.Equals(item.Asset, assetPath, StringComparison.OrdinalIgnoreCase))
                        return true;
            return false;
        }

        private void UnloadUnusedPreviewKind(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || stream != null || loading != null || pending != null || materialRenewal != null || placementTask != null)
                return;
            if (!IsActivelyPreviewed(assetPath) && kinds.TryGetValue(assetPath, out var kind) && kind.Segments.Count == 0)
                UnloadKind(kind);
        }

        private void EvictUnusedKinds()
        {
            var targetBytes = (MaximumObjectTextureBytes * 3) / 4;
            if (evictionCandidates == null)
            {
                var candidates = new List<KindData>();
                foreach (var kind in kinds.Values)
                    if (kind.InstanceCount == 0 && !IsActivelyPreviewed(kind.AssetPath))
                        candidates.Add(kind);
                candidates.Sort((first, second) => first.LastUsedTime.CompareTo(second.LastUsedTime));
                evictionCandidates = new Queue<KindData>(candidates);
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (evictionCandidates.Count > 0 && totalTextureBytes > targetBytes)
            {
                var candidate = evictionCandidates.Dequeue();
                // The camera or a placement preview may have changed since this queue was made.
                if (candidate.InstanceCount == 0 && !IsActivelyPreviewed(candidate.AssetPath) &&
                    kinds.TryGetValue(candidate.AssetPath, out var resident) && ReferenceEquals(resident, candidate))
                {
                    UnloadKind(candidate);
                    placementsDirty = true;
                }
                if (watch.Elapsed.TotalMilliseconds >= UploadBudgetMilliseconds)
                    return;
            }
            evictionCandidates = null;
        }

        private void UnloadKind(KindData kind)
        {
            if (kind == null)
                return;
            kinds.Remove(kind.AssetPath);
            requestedKinds.Remove(kind.AssetPath);
            addedKinds.Remove(kind.AssetPath);
            drawOrder.Remove(kind);
            foreach (var resource in kind.Resources)
            {
                if (resource == null)
                    continue;
                owned.Remove(resource);
                Destroy(resource);
            }
            kind.Resources.Clear();
            foreach (var path in kind.TexturePaths)
            {
                if (!textureRefCounts.TryGetValue(path, out var count))
                    continue;
                if (count > 1)
                {
                    textureRefCounts[path] = count - 1;
                    continue;
                }
                textureRefCounts.Remove(path);
                if (textureBytes.TryGetValue(path, out var bytes))
                {
                    totalTextureBytes = Math.Max(0L, totalTextureBytes - bytes);
                    textureBytes.Remove(path);
                }
                if (textures.TryGetValue(path, out var texture))
                {
                    textures.Remove(path);
                    if (texture != null)
                    {
                        owned.Remove(texture);
                        Destroy(texture);
                    }
                }
            }
            kind.TexturePaths.Clear();
            kind.Mesh = null;
            kind.Materials = null;
            kind.BlendedMaterials = null;
            kind.CrossMaterial = null;
            kind.CrossMaterials = null;
            kind.InstanceCount = 0;
            foreach (var segment in kind.Segments)
            {
                segment.Owner.Stale = true;
                segment.Owner.MissingKinds.Add(kind.AssetPath);
            }
            kind.Segments.Clear();
        }

        private void Own(UnityEngine.Object item)
        {
            if (transientData != null)
                transientOwned.Add(item);
            else
                owned.Add(item);
        }

        // Keep Image unchanged: tree statistics need its original alpha channel.
        private static void PrepareImage(TextureData data)
        {
            var image = data.Image;
            var opaque = image.Channels != 4;
            if (!opaque)
            {
                opaque = true;
                for (var index = 3; index < image.Pixels.Length && opaque; index += 4)
                    opaque = image.Pixels[index] == 255;
            }
            data.UploadChannels = opaque ? 3 : 4;
            if (image.Channels == data.UploadChannels)
            {
                data.UploadPixels = image.Pixels;
                return;
            }
            var pixels = new byte[image.Width * image.Height * data.UploadChannels];
            for (int source = 0, target = 0; target < pixels.Length; source += image.Channels, target += data.UploadChannels)
            {
                pixels[target] = image.Pixels[source];
                pixels[target + 1] = image.Pixels[source + (image.Channels == 1 ? 0 : 1)];
                pixels[target + 2] = image.Pixels[source + (image.Channels == 1 ? 0 : 2)];
            }
            data.UploadPixels = pixels;
        }

        /// <summary>Pixel channels are prepared by the reader; Unity only uploads and compresses them.</summary>
        private Texture2D UploadImage(TextureData data)
        {
            var image = data.Image;
            var texture = new Texture2D(image.Width, image.Height,
                data.UploadChannels == 3 ? TextureFormat.RGB24 : TextureFormat.RGBA32, true);
            texture.SetPixelData(data.UploadPixels, 0);
            texture.Apply(true, false);
            if (ShouldCompressTexture(texture))
                CompressObjectTexture(texture);
            texture.Apply(false, true);
            return texture;
        }

        private bool ShouldCompressTexture(Texture2D texture)
        {
            if (texture == null || texture.width % 4 != 0 || texture.height % 4 != 0)
                return false;
            // Small textures are cheap in VRAM and costly to CPU-compress synchronously on the main thread.
            if (texture.width <= 256 && texture.height <= 256)
                return false;
            // Skip main-thread DXT compression while VRAM usage is comfortably below half the budget.
            return totalTextureBytes >= MaximumObjectTextureBytes / 2;
        }

        private static void CompressObjectTexture(Texture2D texture)
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsTextureCompress))
                texture.Compress(false);
        }

        /// <summary>
        /// The free attachment point nearest to a world position, seen from above, within the reach: a point of a placed
        /// object, attached object or first object of a row on which nothing hangs yet. False where there is none.
        /// </summary>
        public bool TryFindAttachPoint(double worldX, double worldY, double reachMeters, out MapAttachSpot spot)
        {
            spot = null;
            var best = reachMeters * reachMeters;
            if (summary == null)
                return false;

            var occupied = new HashSet<(int ParentId, int PointIndex)>();
            var attachMatrices = new Dictionary<OmsiObjectModel, Matrix4x4[]>();
            foreach (var mapTile in summary.Tiles)
            {
                if (!tilePlacements.TryGetValue(mapTile, out var placements) || placements.AttachParents.Count == 0)
                    continue;
                occupied.Clear();
                foreach (var attached in mapTile.AttachedObjects)
                    occupied.Add((attached.ParentId, attached.AttachPointIndex));
                foreach (var parent in placements.AttachParents)
                {
                    var tile = parent.Tile;
                    var id = parent.Id;
                    var points = parent.Model.AttachPoints;
                    if (!attachMatrices.TryGetValue(parent.Model, out var matrices))
                    {
                        matrices = new Matrix4x4[points.Count];
                        for (var index = 0; index < points.Count; index++)
                            matrices[index] = AttachMatrix(points[index]);
                        attachMatrices.Add(parent.Model, matrices);
                    }
                    for (var index = 0; index < points.Count; index++)
                    {
                        if (occupied.Contains((id, index)))
                            continue;
                        var frame = parent.Frame * matrices[index];
                        var position = frame.GetColumn(3);
                        var dx = position.x + originX - worldX;
                        var dy = position.z + originY - worldY;
                        if (dx * dx + dy * dy > best)
                            continue;
                        best = dx * dx + dy * dy;
                        var forward = frame.MultiplyVector(Vector3.forward);
                        spot = new MapAttachSpot
                        {
                            Tile = tile, ParentId = id, ParentAsset = parent.AssetPath, PointIndex = index, WorldX = position.x + originX, WorldY = position.z + originY,
                            Height = position.y, HeadingDegrees = (Math.Atan2(forward.x, forward.z) * 180.0 / Math.PI + 360.0) % 360.0, Frame = frame
                        };
                    }
                }
            }
            return spot != null;
        }

        /// <summary>
        /// Draws the object about to be placed in this frame while its preview stands at the world place, as when it
        /// snapped onto an attachment point; null draws it upright on the terrain again.
        /// </summary>
        public void SetPlacementFrame(Matrix4x4? frame, double worldX, double worldY)
        {
            previewFrame = frame;
            previewFrameX = worldX;
            previewFrameY = worldY;
        }

        /// <summary>
        /// The frame of an attachment point. OMSI writes its steps for a Direct3D row vector, applied in file order, in
        /// the object frame x right, y forward, z up; Unity has y up and z forward.
        /// </summary>
        private static Matrix4x4 AttachMatrix(OmsiAttachPoint point)
        {
            var matrix = Matrix4x4.identity;
            foreach (var step in point.Steps)
            {
                Matrix4x4 operation;
                switch (step.Kind)
                {
                    case "attach_trans":
                        operation = Matrix4x4.Translate(new Vector3((float)step.X, (float)step.Z, (float)step.Y));
                        break;
                    case "attach_rot_x":
                        operation = Matrix4x4.Rotate(Quaternion.Euler((float)step.X, 0f, 0f));
                        break;
                    case "attach_rot_y":
                        operation = Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, (float)step.X));
                        break;
                    default:
                        operation = Matrix4x4.Rotate(Quaternion.Euler(0f, (float)step.X, 0f));
                        break;
                }
                matrix = operation * matrix;
            }
            return matrix;
        }

        /// <summary>
        /// Draws dragged objects at their preview position until the drag ends; the offsets are in metres east, north
        /// and up and the same for every object, which may lie in different tiles.
        /// </summary>
        public void PreviewMove(IEnumerable<KeyValuePair<OmsiTileSummary, OmsiObjectRecord>> objects, double offsetX, double offsetY,
            double offsetHeight)
        {
            foreach (var pair in objects)
                PreviewPlacement(pair.Key, pair.Value, pair.Value.LocalX + offsetX, pair.Value.LocalY + offsetY, pair.Value.Height + offsetHeight,
                    pair.Value.HeadingDegrees, pair.Value.PitchDegrees, pair.Value.BankDegrees);
        }

        /// <summary>Draws an object turned to a preview heading until the drag ends.</summary>
        public void PreviewHeading(OmsiTileSummary tile, OmsiObjectRecord item, double headingDegrees)
        {
            if (item != null)
                PreviewPlacement(tile, item, item.LocalX, item.LocalY, item.Height, headingDegrees, item.PitchDegrees, item.BankDegrees);
        }

        /// <summary>Draws an object turned to a preview orientation until the drag ends.</summary>
        public void PreviewOrientation(OmsiTileSummary tile, OmsiObjectRecord item, double headingDegrees, double pitchDegrees, double bankDegrees)
        {
            if (item != null)
                PreviewPlacement(tile, item, item.LocalX, item.LocalY, item.Height, headingDegrees, pitchDegrees, bankDegrees);
        }

        /// <summary>True when the object joins splines, like a crossing; the editor does not tilt such objects.</summary>
        public bool HasSplineHelper(string assetPath)
        {
            return assetPath != null && kinds.TryGetValue(assetPath, out var kind) && kind.Model.HasSplineHelper;
        }

        /// <summary>
        /// The ground height under a world position relative to the map origin, as objects stand on it; used to move
        /// objects in the 3D view.
        /// </summary>
        public double GroundHeight(double mapX, double mapY)
        {
            return GroundAt(mapX + originX, mapY + originY);
        }

        /// <summary>Returns to the stored placements; a committed edit arrives through <see cref="RefreshPlacements"/>.</summary>
        public void EndPreview()
        {
            placementRevision++;
            foreach (var segment in previewSegments)
            {
                segment.Previews = null;
                segment.Owner.Stale = true;
                segment.Kind.Dirty = true;
            }
            previewSegments.Clear();
            previewFrames.Clear();
            placementsDirty = true;
        }

        /// <summary>Draws an object at a preview position and orientation until the drag ends, such as one of a group being turned.</summary>
        public void PreviewPlacement(OmsiTileSummary tile, OmsiObjectRecord item, double localX, double localY, double height,
            double headingDegrees, double pitchDegrees, double bankDegrees)
        {
            if (tile == null || item == null || !instanceOf.TryGetValue(item, out var place) || place.Kind.Mesh == null)
                return;
            var frame = PlacementFrame(place.Kind.Model, tile, localX, localY, height, headingDegrees, pitchDegrees, bankDegrees);
            previewFrames[item] = frame;
            ApplyPlacementPreview(place, frame);
        }

        private void ApplyPlacementPreview(Placement place, Matrix4x4 frame)
        {
            if (place.Kind.Mesh == null)
                return;
            place.Frame = frame;
            var segment = place.Segment;
            SetFromFrame(segment, place.Index, frame);
            var bounds = PlacementBounds(place.Kind, frame);
            Grow(segment, bounds);
            if (segment.Previews == null)
            {
                segment.Previews = new SortedDictionary<int, PreviewInstance>();
                previewSegments.Add(segment);
            }
            if (!segment.Previews.TryGetValue(place.Index, out var preview))
                segment.Previews.Add(place.Index, preview = new PreviewInstance());
            preview.Bounds = bounds;
            if (segment.Owner.Visible || preview.Visible)
                place.Kind.Dirty = true;
        }

        /// <summary>
        /// The frame an object is drawn in, including a drag preview, and the box around its model in that frame.
        /// False for objects without a model.
        /// </summary>
        public bool TryGetPlacement(OmsiObjectRecord item, out Matrix4x4 frame, out Bounds bounds)
        {
            frame = Matrix4x4.identity;
            bounds = default;
            if (item == null || !instanceOf.TryGetValue(item, out var place) || place.Kind.Mesh == null)
                return false;
            frame = place.Frame;
            bounds = LocalBounds(place.Kind);
            return true;
        }

        /// <summary>
        /// The editable object nearest along a ray in map-relative metres with y up: placed objects, not attached ones
        /// or rows along splines. Models are hit by their triangles, trees by the box around crown and trunk.
        /// </summary>
        public bool TryPick(Ray ray, out OmsiTileSummary tile, out OmsiObjectRecord item, out float distance)
        {
            return TryPick(ray, visibilityWindow, out tile, out item, out distance);
        }

        /// <summary>Picks using the caller's current view, which may have changed since the last renderer update.</summary>
        public bool TryPick(Ray ray, TileVisibilityWindow window, out OmsiTileSummary tile, out OmsiObjectRecord item, out float distance)
        {
            tile = null;
            item = null;
            distance = float.MaxValue;
            foreach (var placements in tilePlacements.Values)
            {
                if (!window.ContainsTile(placements.Tile.X, placements.Tile.Y) || !placements.HasObjectBounds ||
                    !placements.ObjectBounds.IntersectRay(ray, out var tileDistance) || tileDistance > distance)
                    continue;
                foreach (var record in placements.Placed)
                {
                    if (!instanceOf.TryGetValue(record, out var place) || place.Kind.Mesh == null)
                        continue;
                    var bounds = LocalBounds(place.Kind);
                    // A sphere around the box rules out most objects cheaply.
                    var centre = place.Frame.MultiplyPoint3x4(bounds.center);
                    var toCentre = centre - ray.origin;
                    var along = Vector3.Dot(toCentre, ray.direction);
                    var radius = bounds.extents.magnitude;
                    if (along < -radius || (toCentre - ray.direction * along).sqrMagnitude > radius * radius)
                        continue;

                    var inverse = place.Frame.inverse;
                    var localRay = new Ray(inverse.MultiplyPoint3x4(ray.origin), inverse.MultiplyVector(ray.direction));
                    if (!bounds.IntersectRay(localRay, out var boxDistance) || boxDistance >= distance)
                        continue;
                    var hit = boxDistance;
                    if (!place.Kind.Model.IsTree && !TryHitTriangles(place.Kind.Model, localRay, out hit))
                        continue;
                    if (hit >= distance)
                        continue;
                    distance = hit;
                    tile = place.Tile;
                    item = record;
                }
            }
            return item != null;
        }

        /// <summary>
        /// The box around a kind in its placement frame; a tree's covers trunk and crown, which the drawn instances
        /// scale from unit meshes.
        /// </summary>
        private static Bounds LocalBounds(KindData kind)
        {
            if (kind.Extent.HasValue)
                return kind.Extent.Value;
            var model = kind.Model;
            if (!model.IsTree)
                return kind.MeshBounds;
            var radius = (float)model.TreeRadius;
            var height = (float)model.TreeHeight + radius * 0.6f;
            return new Bounds(new Vector3(0f, height * 0.5f, 0f), new Vector3(radius * 2f, height, radius * 2f));
        }

        /// <summary>The nearest triangle of a model along a ray in its frame; both sides count.</summary>
        private static bool TryHitTriangles(OmsiObjectModel model, Ray ray, out float distance)
        {
            distance = float.MaxValue;
            var positions = model.Positions;
            foreach (var triangles in model.Triangles)
            {
                for (var index = 0; index + 2 < triangles.Count; index += 3)
                {
                    var a = Vertex(positions, triangles[index]);
                    var b = Vertex(positions, triangles[index + 1]);
                    var c = Vertex(positions, triangles[index + 2]);
                    if (TryHitTriangle(ray, a, b, c, out var hit) && hit < distance)
                        distance = hit;
                }
            }
            return distance < float.MaxValue;
        }

        private static Vector3 Vertex(List<float> positions, int index)
        {
            return new Vector3(positions[index * 3], positions[index * 3 + 1], positions[index * 3 + 2]);
        }

        /// <summary>Möller–Trumbore ray and triangle test.</summary>
        private static bool TryHitTriangle(Ray ray, Vector3 a, Vector3 b, Vector3 c, out float distance)
        {
            distance = 0f;
            var edge1 = b - a;
            var edge2 = c - a;
            var p = Vector3.Cross(ray.direction, edge2);
            var determinant = Vector3.Dot(edge1, p);
            if (Mathf.Abs(determinant) < 1e-9f)
                return false;
            var inverse = 1f / determinant;
            var t = ray.origin - a;
            var u = Vector3.Dot(t, p) * inverse;
            if (u < 0f || u > 1f)
                return false;
            var q = Vector3.Cross(t, edge1);
            var v = Vector3.Dot(ray.direction, q) * inverse;
            if (v < 0f || u + v > 1f)
                return false;
            distance = Vector3.Dot(edge2, q) * inverse;
            return distance > 0f;
        }

        /// <summary>
        /// The instance matrix of an object standing in this frame. A tree's crown sits at its mean height, above the
        /// roads it may overhang; its crossed planes (<see cref="CrossMatrix"/>) stand in the frame, as tall as the tree
        /// and as wide as its crown.
        /// </summary>
        private static Matrix4x4 InstanceMatrix(OmsiObjectModel model, Matrix4x4 frame)
        {
            if (!model.IsTree)
                return frame;
            var radius = (float)model.TreeRadius;
            return frame * Matrix4x4.TRS(new Vector3(0f, (float)model.TreeHeight, 0f), Quaternion.identity, new Vector3(radius, radius, radius));
        }

        private static Matrix4x4 CrossMatrix(OmsiObjectModel model, Matrix4x4 frame)
        {
            var radius = (float)model.TreeRadius;
            return frame * Matrix4x4.Scale(new Vector3(radius, (float)model.TreeHeight, radius));
        }

        /// <summary>
        /// Shows the object about to be placed under the pointer, standing where a click would put it; null asset or
        /// position hides it. A kind not read yet is read in the background and appears when it is ready.
        /// </summary>
        /// <param name="mapPosition">Map-relative metres, as the map view reports them.</param>
        /// <param name="height">The absolute height it snapped to, such as a junction on a road; null stands it on the terrain.</param>
        public void SetPlacementPreview(string assetPath, Vector2? mapPosition, double headingDegrees, double? height = null)
        {
            var previous = previewAsset;
            // The kind is read as soon as placement starts, before the pointer reaches the map.
            previewAsset = assetPath;
            previewPosition = mapPosition;
            previewHeading = headingDegrees;
            previewHeight = height;
            if (!string.Equals(previous, assetPath, StringComparison.OrdinalIgnoreCase))
                UnloadUnusedPreviewKind(previous);
        }

        /// <summary>Shows a group of objects about to be put down, as pasted from the clipboard; null hides it.</summary>
        public void SetGroupPreview(List<GroupPreviewObject> objects)
        {
            groupPreview = objects != null && objects.Count > 0 ? objects : null;
        }

        /// <summary>
        /// Shows a row about to be laid along a road: the object at each place it would stand; null or no places hide it.
        /// A kind not read yet is read in the background and appears when it is ready.
        /// </summary>
        public void SetRowPreview(string assetPath, IEnumerable<OmsiPlacedAttachment> objects)
        {
            var previous = rowPreviewAsset;
            rowPreviewAsset = assetPath;
            rowPreview.Clear();
            if (assetPath != null && objects != null)
                rowPreview.AddRange(objects);
            if (!string.Equals(previous, assetPath, StringComparison.OrdinalIgnoreCase))
                UnloadUnusedPreviewKind(previous);
        }

        /// <summary>
        /// Position on the map, standing on the terrain under it unless the height is absolute, turned clockwise by the
        /// heading as OMSI does.
        /// </summary>
        private Matrix4x4 PlacementFrame(OmsiObjectModel model, OmsiTileSummary tile, double localX, double localY, double height,
            double headingDegrees, double pitchDegrees, double bankDegrees)
        {
            var worldX = tile.X * tileSize + localX;
            var worldY = tile.Y * tileSize + localY;
            var ground = model.HasAbsoluteHeight ? 0.0 : GroundAt(worldX, worldY);
            var position = new Vector3((float)(worldX - originX), (float)(ground + height), (float)(worldY - originY));
            return Matrix4x4.TRS(position, Orientation(headingDegrees, pitchDegrees, bankDegrees), Vector3.one);
        }

        /// <summary>
        /// OMSI's object rotation: bank about the forward axis, then pitch about the right axis, then heading about the
        /// up axis, as Direct3D's yaw-pitch-roll. Unity's Euler angles turn in the same order and the same senses, as both
        /// use a left-handed frame with y up; positive pitch lowers the front, which matches pitched objects on slopes.
        /// </summary>
        public static Quaternion Orientation(double headingDegrees, double pitchDegrees, double bankDegrees)
        {
            return Quaternion.Euler((float)pitchDegrees, (float)headingDegrees, (float)bankDegrees);
        }

        /// <summary>
        /// The orientation of an object of a row: upright, turned by its heading; with the tilt flag the road's frame (its direction, tilted by gradient and
        /// cant) with the object's own turn inside it.
        /// </summary>
        internal static Quaternion RowOrientation(OmsiPlacedAttachment placed)
        {
            if (placed.PitchDegrees == 0.0 && placed.BankDegrees == 0.0 && placed.TurnDegrees == 0.0)
                return Quaternion.Euler(0f, (float)placed.HeadingDegrees, 0f);
            return Orientation(placed.HeadingDegrees - placed.TurnDegrees, placed.PitchDegrees, placed.BankDegrees) * Quaternion.Euler(0f, (float)placed.TurnDegrees, 0f);
        }

        /// <summary>Terrain height at a world position, from the tile that contains it; 0 where no terrain was read.</summary>
        private double GroundAt(double worldX, double worldY)
        {
            var tileX = (int)Math.Floor(worldX / tileSize);
            var tileY = (int)Math.Floor(worldY / tileSize);
            return terrains.TryGetValue(TileKey(tileX, tileY), out var terrain)
                ? terrain.HeightAt(worldX - tileX * tileSize, worldY - tileY * tileSize, tileSize)
                : 0.0;
        }

        /// <summary>
        /// A flat dome of radius 1 and height 0.6 for tree crowns. Its normals give the crown light and shade; the texture
        /// coordinates project the crown of a side-view texture from above, north at the top of the image.
        /// </summary>
        private static Mesh CreateCrown()
        {
            const int rings = 6;
            const int segments = 24;
            const float height = 0.6f;
            var vertices = new List<Vector3> { new Vector3(0f, height, 0f) };
            var normals = new List<Vector3> { Vector3.up };
            var uvs = new List<Vector2> { new Vector2(0.5f, 0.5f) };
            var triangles = new List<int>();
            for (var ring = 1; ring <= rings; ring++)
            {
                var radius = (float)ring / rings;
                var y = height * Mathf.Sqrt(Mathf.Max(0f, 1f - radius * radius));
                for (var segment = 0; segment < segments; segment++)
                {
                    var angle = 2f * Mathf.PI * segment / segments;
                    var x = radius * Mathf.Cos(angle);
                    var z = radius * Mathf.Sin(angle);
                    vertices.Add(new Vector3(x, y, z));
                    // The normal of the ellipsoid with semi-axes 1, height and 1.
                    normals.Add(new Vector3(x, y / (height * height), z).normalized);
                    uvs.Add(new Vector2(0.5f + 0.5f * x, 0.5f - 0.5f * z));
                }
            }
            for (var segment = 0; segment < segments; segment++)
                triangles.AddRange(new[] { 0, 1 + (segment + 1) % segments, 1 + segment });
            for (var ring = 1; ring < rings; ring++)
            {
                var inner = 1 + (ring - 1) * segments;
                var outer = 1 + ring * segments;
                for (var segment = 0; segment < segments; segment++)
                {
                    var next = (segment + 1) % segments;
                    triangles.AddRange(new[] { inner + segment, inner + next, outer + segment, inner + next, outer + next, outer + segment });
                }
            }
            var mesh = new Mesh { name = "Tree crown dome" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Two upright planes crossing at right angles, 2 wide and 1 high from the ground, for trees in the 3D view. The
        /// whole side-view texture covers each plane, its top row at the top; normals point up so both planes are lit
        /// alike.
        /// </summary>
        private static Mesh CreateCross()
        {
            var vertices = new[]
            {
                new Vector3(-1f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f), new Vector3(-1f, 1f, 0f),
                new Vector3(0f, 0f, -1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 1f, 1f), new Vector3(0f, 1f, -1f)
            };
            var uvs = new[]
            {
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f), new Vector2(0f, 0f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f), new Vector2(0f, 0f)
            };
            var normals = new Vector3[vertices.Length];
            for (var index = 0; index < normals.Length; index++)
                normals[index] = Vector3.up;
            var mesh = new Mesh { name = "Tree planes", vertices = vertices, normals = normals, uv = uvs, triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 } };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>A flat disc of radius 1 facing up, for tree crowns.</summary>
        private static Mesh CreateDisc()
        {
            const int segments = 20;
            var vertices = new Vector3[segments + 1];
            var normals = new Vector3[segments + 1];
            var triangles = new int[segments * 3];
            normals[0] = Vector3.up;
            for (var index = 0; index < segments; index++)
            {
                var angle = 2f * Mathf.PI * index / segments;
                vertices[index + 1] = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                normals[index + 1] = Vector3.up;
                triangles[index * 3] = 0;
                triangles[index * 3 + 1] = index + 1;
                triangles[index * 3 + 2] = (index + 1) % segments + 1;
            }
            return new Mesh { name = "Tree crown", vertices = vertices, normals = normals, uv = new Vector2[segments + 1], triangles = triangles };
        }

        private void OnDestroy()
        {
            Clear();
            ReleasePreviews();
            if (treeDisc != null)
                Destroy(treeDisc);
            if (treeCrown != null)
                Destroy(treeCrown);
            if (treeCross != null)
                Destroy(treeCross);
        }
    }
}
