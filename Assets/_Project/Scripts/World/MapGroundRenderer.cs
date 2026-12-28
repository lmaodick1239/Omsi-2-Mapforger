using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.Rendering;

namespace OmsiMapEditor.World
{
    /// <summary>
    /// Draws the textured ground of a map and the splines on it from above. Every tile is a quad on the XZ plane (x
    /// east, z north, metres relative to the map origin) with one mesh per ground texture; the splines of a tile are
    /// extruded from their .sli profiles into one mesh per texture, at their real heights. Where OMSI cuts the terrain
    /// away, under crossings with a terrain hole and along spline profiles with one, a hole mask per tile leaves the
    /// ground out. An orthographic camera looks straight down and renders into the screen rectangle of the map view,
    /// below the UI. The masks of the ground textures are read only for tiles near the view and dropped again for tiles
    /// long out of it, so large maps load fast and keep a bounded amount of them in memory.
    /// </summary>
    public sealed partial class MapGroundRenderer : MonoBehaviour
    {
        /// <summary>Layer of the ground meshes; only the ground camera renders it.</summary>
        public const int GroundLayer = 8;

        /// <summary>Vertical field of view of the 3D view in degrees; the map view projects with the same value.</summary>
        public const float OrbitFieldOfView = 45f;

        /// <summary>Above any terrain; an orthographic camera keeps depth precision linear over its range.</summary>
        private const float CameraHeight = 10000f;

        /// <summary>Spline surfaces come after every ground texture; those with alpha come last.</summary>
        private const int SplineQueue = 3100;

        private static readonly Color MapBackgroundColour = new Color(0.059f, 0.071f, 0.086f, 1f);
        private static readonly Color SkyColour = new Color(0.62f, 0.72f, 0.82f, 1f);
        private const int AlphaSplineQueue = 3200;

        /// <summary>Texture uploads per frame stop after this many milliseconds, so the UI stays responsive.</summary>
        private const float UploadBudgetMilliseconds = 8f;

        /// <summary>At most this many tiles keep their masks; the ones out of view longest are dropped first.</summary>
        private const int MaximumMaskTiles = 96;

        /// <summary>From above, masks are read only while the view shows at most this many metres from top to bottom.</summary>
        private const float MaskViewMeters = 3000f;

        /// <summary>Tiles a decode task reads at once, so nearby tiles show their masks soon.</summary>
        private const int MaskTilesPerTask = 12;

        /// <summary>Ground and spline textures are capped to this edge length and compressed before staying in VRAM.</summary>
        private const int MaximumTextureSize = 1024;

        private sealed class PreparedGroundImage
        {
            public int Width;
            public int Height;
            public int Channels;
            public bool Compress;
            public byte[] Pixels;
        }

        private sealed class TerrainGeometry
        {
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uvs;
            public Bounds Bounds;
        }

        private sealed class TerrainRefreshResult
        {
            public int Generation;
            public int WriteCount;
            public readonly Dictionary<long, OmsiTerrain> Terrains = new Dictionary<long, OmsiTerrain>();
            public readonly Dictionary<long, TerrainGeometry> Geometry = new Dictionary<long, TerrainGeometry>();
            public readonly List<string> Problems = new List<string>();
        }

        private readonly Dictionary<long, string> pendingTerrainPaths = new Dictionary<long, string>();
        private Task<TerrainRefreshResult> terrainRefreshTask;
        private int terrainRefreshGeneration;
        private readonly Queue<KeyValuePair<long, TerrainGeometry>> terrainUploads = new Queue<KeyValuePair<long, TerrainGeometry>>();
        public event Action<IReadOnlyDictionary<long, OmsiTerrain>> TerrainParsed;

        internal IReadOnlyDictionary<long, OmsiTerrain> ParsedTerrain { get; private set; }

        private sealed class LayerData
        {
            public OmsiGroundTexture Definition;
            public PreparedGroundImage Texture;
            public PreparedGroundImage Detail;
        }

        private sealed class TileData
        {
            public int X;
            public int Y;

            /// <summary>Mask files by ground texture index, read when the tile comes into view; the first texture has none.</summary>
            public readonly List<KeyValuePair<int, string>> MaskPaths = new List<KeyValuePair<int, string>>();

            public readonly List<SplineBatch> Splines = new List<SplineBatch>();

            /// <summary>The tile's heights, or null when it has no terrain file; the tile is then flat at height 0.</summary>
            public OmsiTerrain Terrain;
            public TerrainGeometry Geometry;

            /// <summary>Where the terrain is cut away, or null when the tile has no hole.</summary>
            public OmsiTerrainHoleMask Holes;
        }

        /// <summary>The surfaces of all splines of a tile that share one texture, relative to the tile corner.</summary>
        private sealed class SplineBatch
        {
            public string TextureKey;
            public readonly List<Vector3> Vertices = new List<Vector3>();
            public readonly List<Vector2> Uvs = new List<Vector2>();
            public readonly List<int> Triangles = new List<int>();
        }

        private sealed class SplineTextureData
        {
            public bool UsesAlpha;

            /// <summary>Decoded image, or null when <see cref="Prepared"/> or <see cref="Encoded"/> holds a JPEG or PNG.</summary>
            public PreparedGroundImage Image;

            /// <summary>Worker-decoded PNG or JPEG in bottom-up Unity row order, or null when falling back to <see cref="Encoded"/>.</summary>
            public StbImageSharp.ImageResult Prepared;

            public byte[] Encoded;
        }

        private sealed class GroundData
        {
            public readonly List<LayerData> Layers = new List<LayerData>();
            public readonly List<TileData> Tiles = new List<TileData>();
            public readonly Dictionary<string, SplineTextureData> SplineTextures = new Dictionary<string, SplineTextureData>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Problems = new List<string>();
            public int SplineCount;
            public int DrawnSplineCount;
            public int HoleTileCount;
            public HoleSources Holes;

            /// <summary>Spline types without a surface from above that show as lines, by asset path.</summary>
            public readonly Dictionary<string, OmsiSplineLineKind> LineKinds = new Dictionary<string, OmsiSplineLineKind>(StringComparer.OrdinalIgnoreCase);
            public int LineSplineCount;
        }

        /// <summary>A built tile: where it is, its ground mesh, and the mask layers it has while it is near the view.</summary>
        private sealed class TileState
        {
            public long Key;
            public int X;
            public int Y;
            public Vector3 Position;
            public Mesh Mesh;
            public List<KeyValuePair<int, string>> MaskPaths;
            public readonly List<GameObject> MaskLayers = new List<GameObject>();
            public readonly List<UnityEngine.Object> MaskResources = new List<UnityEngine.Object>();
            public readonly Dictionary<int, Material> MaskMaterialsByLayer = new Dictionary<int, Material>();
            public readonly Dictionary<int, Texture2D> MaskTexturesByLayer = new Dictionary<int, Texture2D>();
            public bool MasksLoaded;
            public bool MasksLoading;
            public float LastWanted;

            /// <summary>Counts how often the masks changed on disk (painting); a read that began before the last change is dropped.</summary>
            public int MaskVersion;

            /// <summary>The version the masks being read were asked for at.</summary>
            public int RequestedVersion;
        }

        /// <summary>Decoded masks of a tile, waiting to be uploaded.</summary>
        private sealed class DecodedMasks
        {
            public long Key;
            public int Version;
            public readonly List<KeyValuePair<int, OmsiImage>> Masks = new List<KeyValuePair<int, OmsiImage>>();
        }

        private readonly Dictionary<long, TileState> tileStates = new Dictionary<long, TileState>();
        private readonly Dictionary<long, bool> tileInVisibilityRange = new Dictionary<long, bool>();
        private TileVisibilityWindow visibilityWindow = TileVisibilityWindow.Unlimited;
        private readonly Queue<DecodedMasks> decodedMasks = new Queue<DecodedMasks>();
        private Task<List<DecodedMasks>> maskTask;
        private Task<List<MaskProbeResult>> maskProbeTask;
        private readonly Dictionary<long, MaskProbeResult> pendingMaskProbes = new Dictionary<long, MaskProbeResult>();

        private sealed class MaskProbeResult
        {
            public long Key;
            public int Version;
            public List<KeyValuePair<int, string>> Paths;
        }
        private IOmsiFileSource maskSource;
        private float nextMaskCheck;
        private readonly List<string> maskProblems = new List<string>();

        // The last view, for choosing the tiles whose masks are read: map-relative centre, and either the size seen
        // from above or the 3D camera's distance.
        private Vector2 viewCenter;
        private Vector2 viewHalfSize;
        private float orbitDistance;
        private bool viewIsOrbit;
        private bool hasViewForMasks;

        private Camera groundCamera;
        private Transform groundRoot;
        private Shader shader;
        private Shader splineShader;

        // The water surfaces of tiles with [water], one quad each at their corner heights.
        private Transform waterRoot;
        private readonly List<UnityEngine.Object> waterResources = new List<UnityEngine.Object>();
        private readonly Dictionary<long, List<GameObject>> waterSurfaces = new Dictionary<long, List<GameObject>>();

        // The map whose water is drawn, drawn again once the ground's terrain is loaded.
        private OmsiMapSummary waterSummary;
        private sealed class WaterTile
        {
            public int X;
            public int Y;
            public float[] Water;
        }

        private readonly List<WaterTile> pendingWaterTiles = new List<WaterTile>();
        private int pendingWaterTile;
        private double waterTileSize;
        private bool terrainWaterRefresh;
        private readonly Queue<UnityEngine.Object> waterRetirements = new Queue<UnityEngine.Object>();

        // Pictures from the air laid over each tile's ground, drawn over the ground textures and under the splines, with
        // one opacity for all. The pictures outlive a new load of the same map; their surfaces follow the ground.
        private readonly Dictionary<long, Texture2D> imageryTextures = new Dictionary<long, Texture2D>();
        private readonly Dictionary<long, MeshRenderer> imagerySurfaces = new Dictionary<long, MeshRenderer>();
        private readonly Dictionary<long, List<MeshRenderer>> duplicateImagerySurfaces = new Dictionary<long, List<MeshRenderer>>();

        // Where a tile's picture lies after the map's place on the Earth changed since it was cut: scale, turn (counter-clockwise,
        // degrees) and move of the map's metres, so the picture shows the ground it was cut from at the new place.
        private readonly Dictionary<long, double[]> imageryPlacements = new Dictionary<long, double[]>();

        // The grid a moved picture lies on: its points moved by the placement, each at the terrain's height where it lands.
        private readonly Dictionary<long, Mesh> imageryPlacedMeshes = new Dictionary<long, Mesh>();

        // Tiles whose picture lies less opaque than the others or is hidden (0), as a factor on the opacity.
        private readonly Dictionary<long, float> imageryTileOpacity = new Dictionary<long, float>();

        // Full pictures of tiles near the view while zoomed in, shown in place of their smaller copy.
        private readonly Dictionary<long, Texture2D> sharpTextures = new Dictionary<long, Texture2D>();
        private Transform imageryRoot;
        private float imageryOpacity = 1f;
        private bool imageryVisible = true;
        private const int ImageryQueue = 3090;
        private readonly Dictionary<string, Material> splineMaterials = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        // The spline meshes of each tile, so changed splines can be built again without reading the whole map.
        private readonly Dictionary<long, List<GameObject>> tileSplineObjects = new Dictionary<long, List<GameObject>>();

        // Tiles changed while the ground was still loading; their splines and terrain are built again once it is done,
        // since the load read them before the change.
        private readonly List<OmsiTileSummary> queuedSplineTiles = new List<OmsiTileSummary>();
        private readonly List<OmsiTileSummary> queuedTerrainTiles = new List<OmsiTileSummary>();
        private string loadedInstallationRoot;
        private OmsiSplineProfileCatalog refreshProfiles;
        private OmsiJunctionCatalog refreshJunctions;
        private readonly Dictionary<string, SplineTextureData> refreshTextures = new Dictionary<string, SplineTextureData>(StringComparer.OrdinalIgnoreCase);
        private Mesh tileMesh;
        private double tileSize;
        private double originX;
        private double originY;
        // Counts maps; a read that finishes after another map was opened is dropped.
        private int generation;
        private int loadingGeneration;
        private Task<GroundData> loading;
        private GroundData pending;
        private int pendingTile;
        private int pendingLayer;
        private readonly Dictionary<PreparedGroundImage, Texture2D> pendingLayerTextures = new Dictionary<PreparedGroundImage, Texture2D>();
        private bool pendingTileGroundBuilt;
        private int pendingSplineBatch;
        private readonly Dictionary<int, Material> layerMaterials = new Dictionary<int, Material>();

        // Copies of the base material for tiles with terrain holes.
        private readonly List<Material> holeBaseMaterials = new List<Material>();

        /// <summary>The renderers of each tile's ground layers, by tile key, so holes can be cut again after edits.</summary>
        private readonly Dictionary<long, List<MeshRenderer>> tileMaterials = new Dictionary<long, List<MeshRenderer>>();
        private readonly Dictionary<long, List<MeshRenderer>> duplicateGroundSurfaces = new Dictionary<long, List<MeshRenderer>>();
        private readonly Dictionary<long, Texture2D> holeTextures = new Dictionary<long, Texture2D>();

        /// <summary>What the holes of the open map were built from; null until the ground is read.</summary>
        private HoleSources holes;

        /// <summary>The newest map summary the renderer saw, so a changed road type can cut the holes again by itself.</summary>
        private OmsiMapSummary holeSummary;

        /// <summary>A road type changed while the ground was loading; the holes need fresh profiles once it is done.</summary>
        private bool holeProfilesStale;
        private bool queuedHoleRefresh;

        private sealed class HoleSources
        {
            public OmsiTerrainHoleCatalog Catalog;
            public OmsiSplineProfileCatalog Profiles;
            public HashSet<long> Tiles;
            public Dictionary<long, string> TileSignatures;
        }

        private sealed class HoleRefreshResult
        {
            public int Generation;
            public HashSet<long> TargetTiles;
            public Dictionary<long, OmsiTerrainHoleMask> Masks;
            public Dictionary<long, string> Signatures;
        }

        private readonly Queue<KeyValuePair<long, OmsiTerrainHoleMask>> holeUploads = new Queue<KeyValuePair<long, OmsiTerrainHoleMask>>();
        private SplineRefreshResult splineUploads;
        private int refreshSplineTile;
        private int refreshSplineBatch;
        private bool refreshSplineCleared;
        private Task<HoleRefreshResult> holeRefreshTask;
        private int holeRefreshGeneration;
        private HashSet<long> pendingHoleTiles;

        private sealed class SplineRefreshResult
        {
            public int Generation;
            public readonly List<TileData> Tiles = new List<TileData>();
            public readonly Dictionary<string, SplineTextureData> Textures = new Dictionary<string, SplineTextureData>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, OmsiSplineLineKind> LineKinds = new Dictionary<string, OmsiSplineLineKind>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Problems = new List<string>();
        }

        private Task<SplineRefreshResult> splineRefreshTask;
        private int splineRefreshGeneration;
        private readonly Dictionary<long, OmsiTileSummary> pendingSplineTiles = new Dictionary<long, OmsiTileSummary>();
        private readonly HashSet<UnityEngine.Object> owned = new HashSet<UnityEngine.Object>();
        private bool groundVisible = true;
        private bool threeDimensional;

        /// <summary>
        /// True for splines whose terrain the editor fitted below their surface (ADR 107): they cut no alignment hole into the ground drawn here,
        /// as openOMSI draws it uncut. Asked on the main thread only; null cuts every alignment hole.
        /// </summary>
        public Func<OmsiSplineRecord, bool> GroundFittedBelow { get; set; }

        // Heights by tile, for placing the 3D camera on the ground.
        private readonly Dictionary<long, OmsiTerrain> terrains = new Dictionary<long, OmsiTerrain>();

        /// <summary>Raised on the main thread when the ground of a map is complete, with a short report.</summary>
        public event Action<string> Loaded;

        /// <summary>
        /// Spline types of the open map that have no surface seen from above, such as overhead lines and fences, by asset
        /// path; empty until the ground is read.
        /// </summary>
        public IReadOnlyDictionary<string, OmsiSplineLineKind> SplineLineKinds { get; private set; } =
            new Dictionary<string, OmsiSplineLineKind>();

        /// <summary>
        /// True while the map's ground is read or built, and while masks of tiles in view are still read or uploaded, so
        /// a screenshot waits for them.
        /// </summary>
        public bool IsLoading => loading != null || pending != null || maskTask != null || decodedMasks.Count > 0 || MasksWanted() || holeRefreshTask != null || splineRefreshTask != null || terrainRefreshTask != null || terrainUploads.Count > 0 || holeUploads.Count > 0 || splineUploads != null || maskProbeTask != null || pendingWaterTile < pendingWaterTiles.Count || waterRetirements.Count > 0 || HasPendingContourSurfaces;

        private sealed class GroundReadProgress
        {
            public int CompletedTiles;
            public int TotalTiles;
            public int CompletedTextures;
            public int TotalTextures;
        }

        private GroundReadProgress readProgress;

        /// <summary>True while the files of a map are read in the background.</summary>
        public bool IsReading => loading != null;

        /// <summary>True while the tiles read are being built, a few each frame.</summary>
        public bool IsBuilding => pending != null;

        /// <summary>Returns live progress of ground terrain, texture, and tile-mask loading for UI indicators.</summary>
        public AssetLoadingProgress GetLoadingProgress()
        {
            var progress = readProgress;
            if (loading != null && progress != null)
            {
                var totalTiles = System.Threading.Volatile.Read(ref progress.TotalTiles);
                var doneTiles = System.Threading.Volatile.Read(ref progress.CompletedTiles);
                var totalTextures = System.Threading.Volatile.Read(ref progress.TotalTextures);
                var doneTextures = System.Threading.Volatile.Read(ref progress.CompletedTextures);
                return new AssetLoadingProgress
                {
                    Active = true,
                    Completed = doneTiles,
                    Total = totalTiles,
                    SecondaryCompleted = doneTextures,
                    SecondaryTotal = totalTextures,
                    Indeterminate = totalTiles == 0 && totalTextures == 0
                };
            }
            if (pending != null)
            {
                return new AssetLoadingProgress
                {
                    Active = true,
                    Completed = pendingTile,
                    Total = pending.Tiles.Count,
                    SecondaryCompleted = pendingLayer,
                    SecondaryTotal = pending.Layers.Count
                };
            }
            if (maskTask != null || decodedMasks.Count > 0)
            {
                return new AssetLoadingProgress
                {
                    Active = true,
                    Indeterminate = true
                };
            }
            return new AssetLoadingProgress { Active = false };
        }

        /// <summary>The camera looking down on the map view; other renderers draw into it too.</summary>
        public Camera ViewCamera => groundCamera;

        public bool GroundVisible
        {
            get => groundVisible;
            set
            {
                groundVisible = value;
                if (groundRoot != null)
                    groundRoot.gameObject.SetActive(value);
            }
        }

        private void Awake()
        {
            shader = Resources.Load<Shader>("MapGroundLayer");
            if (shader == null)
                Debug.LogError("MapGroundLayer.shader was not found in Resources.");
            splineShader = Resources.Load<Shader>("MapSplineSurface");
            if (splineShader == null)
                Debug.LogError("MapSplineSurface.shader was not found in Resources.");
            LoadContourShader();

            var cameraObject = new GameObject("Map Ground Camera");
            cameraObject.transform.SetParent(transform, false);
            cameraObject.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            groundCamera = cameraObject.AddComponent<Camera>();
            groundCamera.orthographic = true;
            groundCamera.clearFlags = CameraClearFlags.SolidColor;
            groundCamera.backgroundColor = MapBackgroundColour;
            groundCamera.cullingMask = 1 << GroundLayer;
            groundCamera.depth = -50f;
            groundCamera.nearClipPlane = 1f;
            groundCamera.farClipPlane = CameraHeight * 2f;
            groundCamera.useOcclusionCulling = false;
            groundCamera.enabled = false;
        }

        /// <summary>
        /// Reads the ground textures and tile masks of a map in the background and builds the ground once they are
        /// decoded. Map files come through <paramref name="source"/>, so a workspace's edited masks count; textures
        /// come from the OMSI installation.
        /// </summary>
        /// <param name="originX">Map origin in world metres, the same the map view draws relative to.</param>
        public void Load(OmsiMapSummary summary, IOmsiFileSource source, string globalConfigRelativePath, string installationRoot,
            double originX, double originY, OmsiSplineProfileCatalog sharedProfiles = null)
        {
            Clear();
            if (summary == null || source == null)
                return;

            holeSummary = summary;
            tileSize = summary.TileSizeMeters;
            loadedInstallationRoot = installationRoot;
            this.originX = originX;
            this.originY = originY;
            maskSource = source;
            refreshProfiles = sharedProfiles ?? (!string.IsNullOrEmpty(installationRoot) ? new OmsiSplineProfileCatalog(installationRoot) : null);
            var profiles = refreshProfiles;
            // Copies, so the worker never sees a list the editor changes.
            var tiles = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>>();
            foreach (var tile in summary.Tiles)
                tiles.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>(tile, tile.Splines.ConvertAll(MapObjectRenderer.SnapshotRecord).ToArray()));
            var placements = Placements(summary);
            // Asked here on the main thread, as the editor's answer reads its session; the worker only looks the splines up.
            var fitted = FittedSplines(summary);
            loadingGeneration = generation;
            var size = tileSize;
            var progress = new GroundReadProgress { TotalTiles = tiles.Count };
            readProgress = progress;
            loading = Task.Run(() => Read(tiles, placements, source, globalConfigRelativePath, installationRoot, size, profiles, fitted, progress));
        }

        /// <summary>The splines <see cref="GroundFittedBelow"/> names, or null when it is not set.</summary>
        private Func<OmsiSplineRecord, bool> FittedSplines(OmsiMapSummary summary)
        {
            var ask = GroundFittedBelow;
            if (ask == null)
                return null;
            var fittedIds = new HashSet<int>();
            foreach (var tile in summary.Tiles)
                foreach (var spline in tile.Splines)
                    if (spline.AlignsTerrain && ask(spline))
                        fittedIds.Add(spline.Id);
            return spline => spline != null && fittedIds.Contains(spline.Id);
        }

        private static List<OmsiHolePlacement> Placements(OmsiMapSummary summary)
        {
            var placements = new List<OmsiHolePlacement>();
            foreach (var tile in summary.Tiles)
                foreach (var item in tile.Objects)
                    placements.Add(Placement(tile, item));
            return placements;
        }

        private static OmsiHolePlacement Placement(OmsiTileSummary tile, OmsiObjectRecord item)
        {
            return new OmsiHolePlacement
            {
                TileX = tile.X, TileY = tile.Y, AssetPath = item.AssetPath, LocalX = item.LocalX, LocalY = item.LocalY,
                HeadingDegrees = item.HeadingDegrees, PitchDegrees = item.PitchDegrees, BankDegrees = item.BankDegrees
            };
        }

        /// <summary>
        /// Cuts the terrain holes again for tiles affected by changed objects or splines, running rasterization in the
        /// background so edits do not freeze the main thread. When <paramref name="changedTiles"/> is null, every tile
        /// is checked.
        /// </summary>
        public void RefreshTerrainHoles(OmsiMapSummary summary, IEnumerable<OmsiTileSummary> changedTiles = null)
        {
            if (summary != null)
                holeSummary = summary;
            if (summary == null)
                return;
            if (loading != null || pending != null)
            {
                queuedHoleRefresh = true;
                return;
            }
            if (holes == null)
                return;

            TryApplyCompletedHoleRefresh();

            var candidateTiles = new HashSet<long>();
            if (changedTiles != null)
            {
                foreach (var tile in changedTiles)
                {
                    if (tile == null)
                        continue;
                    for (var dx = -1; dx <= 1; dx++)
                        for (var dy = -1; dy <= 1; dy++)
                        {
                            var neighborKey = OmsiTerrainHoleCatalog.TileKey(tile.X + dx, tile.Y + dy);
                            if (holes.Tiles.Contains(neighborKey))
                                candidateTiles.Add(neighborKey);
                        }
                }
            }
            else
            {
                foreach (var key in holes.Tiles)
                    candidateTiles.Add(key);
            }
            if (candidateTiles.Count == 0)
                return;

            if (pendingHoleTiles == null)
                pendingHoleTiles = new HashSet<long>();
            pendingHoleTiles.UnionWith(candidateTiles);
            var targetTiles = new HashSet<long>(pendingHoleTiles);
            var neighborhood = ExpandNeighborhood(targetTiles);
            var placements = new List<OmsiHolePlacement>();
            var splines = new List<KeyValuePair<long, OmsiSplineRecord>>();
            var fitted = FittedSplines(summary);
            foreach (var tile in summary.Tiles)
            {
                var key = TileKey(tile.X, tile.Y);
                if (!neighborhood.Contains(key))
                    continue;
                foreach (var item in tile.Objects)
                    placements.Add(Placement(tile, item));
                foreach (var spline in tile.Splines)
                    splines.Add(new KeyValuePair<long, OmsiSplineRecord>(key, MapObjectRenderer.SnapshotRecord(spline)));
            }
            var gen = ++holeRefreshGeneration;
            var catalog = holes.Catalog;
            var profiles = holes.Profiles;
            var signatures = new Dictionary<long, string>(holes.TileSignatures);
            foreach (var pair in holeUploads)
                signatures.Remove(pair.Key);
            var size = tileSize;
            holeUploads.Clear();
            holeRefreshTask = Task.Run(() =>
            {
                var placementsByTile = IndexHolePlacements(catalog, placements);
                var splinesByTile = IndexHoleSplines(splines, profiles);
                var dirtyTiles = new HashSet<long>();
                var updated = new Dictionary<long, string>();
                foreach (var key in targetTiles)
                {
                    var signature = TileHoleSignature(key, placementsByTile, splinesByTile);
                    updated[key] = signature;
                    if (!signatures.TryGetValue(key, out var previous) || previous != signature)
                        dirtyTiles.Add(key);
                }
                return new HoleRefreshResult
                {
                    Generation = gen, TargetTiles = dirtyTiles, Signatures = updated,
                    Masks = catalog.BuildForTiles(placements, splines, profiles, dirtyTiles, size, fitted)
                };
            });
        }

        /// <summary>
        /// Waits synchronously for any active background hole or spline refresh tasks and applies their results on the
        /// main thread immediately.
        /// </summary>
        public void FlushPendingUpdates()
        {
            if (!Application.isBatchMode && Array.IndexOf(Environment.GetCommandLineArgs(), "-screenshot") < 0)
                return;
            if (holeRefreshTask != null)
            {
                var task = holeRefreshTask;
                holeRefreshTask = null;
                try
                {
                    ApplyHoleRefreshResult(task.GetAwaiter().GetResult());
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                    pendingHoleTiles = null;
                }
            }
            if (splineRefreshTask != null)
            {
                var task = splineRefreshTask;
                splineRefreshTask = null;
                try
                {
                    ApplySplineRefreshResult(task.GetAwaiter().GetResult());
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                    pendingSplineTiles.Clear();
                }
            }
            while (holeUploads.Count > 0 || splineUploads != null)
                ContinueRefreshUploads(System.Diagnostics.Stopwatch.StartNew());
        }

        private void TryApplyCompletedHoleRefresh()
        {
            if (holeRefreshTask == null || !holeRefreshTask.IsCompleted)
                return;
            var task = holeRefreshTask;
            holeRefreshTask = null;
            if (task.IsFaulted)
            {
                Debug.LogException(task.Exception);
                pendingHoleTiles = null;
                return;
            }
            ApplyHoleRefreshResult(task.Result);
        }

        private void ApplyHoleRefreshResult(HoleRefreshResult result)
        {
            if (result == null || result.Generation != holeRefreshGeneration)
                return;
            foreach (var pair in result.Signatures)
                holes.TileSignatures[pair.Key] = pair.Value;
            foreach (var key in result.TargetTiles)
            {
                result.Masks.TryGetValue(key, out var mask);
                holeUploads.Enqueue(new KeyValuePair<long, OmsiTerrainHoleMask>(key, mask != null && mask.HolePixelCount > 0 ? mask : null));
            }
            if (holeUploads.Count == 0)
                pendingHoleTiles = null;
        }

        private void ContinueRefreshUploads(System.Diagnostics.Stopwatch watch)
        {
            while (holeUploads.Count > 0 && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
            {
                var pair = holeUploads.Dequeue();
                if (tileMaterials.TryGetValue(pair.Key, out var renderers))
                    ApplyHoles(pair.Key, renderers, pair.Value);
            }
            if (holeUploads.Count == 0 && holeRefreshTask == null)
                pendingHoleTiles = null;
            while (splineUploads != null && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
            {
                if (refreshSplineTile >= splineUploads.Tiles.Count)
                {
                    splineUploads = null;
                    pendingSplineTiles.Clear();
                    break;
                }
                var tile = splineUploads.Tiles[refreshSplineTile];
                var key = TileKey(tile.X, tile.Y);
                if (!refreshSplineCleared)
                {
                    if (tileSplineObjects.TryGetValue(key, out var objects) && objects.Count > 0)
                    {
                        var index = objects.Count - 1;
                        var item = objects[index];
                        objects.RemoveAt(index);
                        var mesh = item.GetComponent<MeshFilter>()?.sharedMesh;
                        if (mesh != null)
                        {
                            owned.Remove(mesh);
                            Destroy(mesh);
                        }
                        Destroy(item);
                        continue;
                    }
                    refreshSplineCleared = true;
                }
                if (refreshSplineBatch < tile.Splines.Count)
                {
                    var position = new Vector3((float)(tile.X * tileSize - originX), 0f, (float)(tile.Y * tileSize - originY));
                    AddSplineBatch("Tile " + tile.X + ", " + tile.Y + " splines", position,
                        tile.Splines[refreshSplineBatch++], splineUploads.Textures, key);
                    ApplyTileVisibility(key, IsTileVisible(tile.X, tile.Y));
                    continue;
                }
                refreshSplineTile++;
                refreshSplineBatch = 0;
                refreshSplineCleared = false;
            }
        }

        private static HashSet<long> ExpandNeighborhood(ISet<long> tiles)
        {
            var neighborhood = new HashSet<long>();
            foreach (var key in tiles)
            {
                var tileX = (int)(key >> 32);
                var tileY = (int)(uint)key;
                for (var dx = -1; dx <= 1; dx++)
                    for (var dy = -1; dy <= 1; dy++)
                        neighborhood.Add(OmsiTerrainHoleCatalog.TileKey(tileX + dx, tileY + dy));
            }
            return neighborhood;
        }

        private static Dictionary<long, List<OmsiHolePlacement>> IndexHolePlacements(OmsiTerrainHoleCatalog catalog,
            List<OmsiHolePlacement> placements)
        {
            var byTile = new Dictionary<long, List<OmsiHolePlacement>>();
            var hasHole = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var placement in placements)
            {
                if (placement.AssetPath == null)
                    continue;
                if (!hasHole.TryGetValue(placement.AssetPath, out var cuts))
                    hasHole[placement.AssetPath] = cuts = catalog.ObjectHole(placement.AssetPath) != null;
                if (!cuts)
                    continue;
                var key = OmsiTerrainHoleCatalog.TileKey(placement.TileX, placement.TileY);
                if (!byTile.TryGetValue(key, out var list))
                    byTile[key] = list = new List<OmsiHolePlacement>();
                list.Add(placement);
            }
            return byTile;
        }

        private static Dictionary<long, List<OmsiSplineRecord>> IndexHoleSplines(List<KeyValuePair<long, OmsiSplineRecord>> splines,
            OmsiSplineProfileCatalog profiles)
        {
            var byTile = new Dictionary<long, List<OmsiSplineRecord>>();
            foreach (var pair in splines)
            {
                var profile = profiles.Get(pair.Value.AssetPath);
                if (profile == null || (profile.TerrainHoles.Count == 0 && !pair.Value.AlignsTerrain))
                    continue;
                if (!byTile.TryGetValue(pair.Key, out var list))
                    byTile[pair.Key] = list = new List<OmsiSplineRecord>();
                list.Add(pair.Value);
            }
            return byTile;
        }

        /// <summary>
        /// Captures the hole-cutting objects and hole/aligned splines in a tile's 3×3 neighborhood as deterministic text;
        /// equal text means identical holes on that tile. Loading and refreshing use the exact same function so the first
        /// edit does not falsely mark untouched tiles dirty.
        /// </summary>
        private static string TileHoleSignature(long tileKey, Dictionary<long, List<OmsiHolePlacement>> placementsByTile,
            Dictionary<long, List<OmsiSplineRecord>> splinesByTile)
        {
            var tileX = (int)(tileKey >> 32);
            var tileY = (int)(uint)tileKey;
            System.Text.StringBuilder text = null;
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    var neighborKey = OmsiTerrainHoleCatalog.TileKey(tileX + dx, tileY + dy);
                    if (placementsByTile.TryGetValue(neighborKey, out var placements))
                    {
                        text = text ?? new System.Text.StringBuilder();
                        foreach (var placement in placements)
                        {
                            text.Append(placement.TileX).Append(',').Append(placement.TileY).Append(',').Append(placement.AssetPath).Append(',')
                                .Append(placement.LocalX.ToString("R")).Append(',').Append(placement.LocalY.ToString("R")).Append(',')
                                .Append(placement.HeadingDegrees.ToString("R")).Append(',').Append(placement.PitchDegrees.ToString("R")).Append(',')
                                .Append(placement.BankDegrees.ToString("R")).Append(';');
                        }
                    }
                    if (splinesByTile.TryGetValue(neighborKey, out var splines))
                    {
                        text = text ?? new System.Text.StringBuilder();
                        text.Append('|').Append(tileX + dx).Append(',').Append(tileY + dy).Append(':');
                        foreach (var spline in splines)
                        {
                            text.Append(spline.Id).Append(',').Append(spline.AssetPath).Append(',')
                                .Append(spline.LocalX.ToString("R")).Append(',').Append(spline.LocalY.ToString("R")).Append(',')
                                .Append(spline.HeadingDegrees.ToString("R")).Append(',').Append(spline.LengthMeters.ToString("R")).Append(',')
                                .Append(spline.RadiusMeters.ToString("R")).Append(',').Append(spline.AlignsTerrain ? '1' : '0').Append(',')
                                .Append(spline.IsMirrored ? '1' : '0').Append(',')
                                .Append(spline.PreviousId == 0 ? '1' : '0').Append(',')
                                .Append(spline.NextId == 0 ? '1' : '0').Append(',')
                                .Append((spline.SkewStart ?? 0.0).ToString("R")).Append(',')
                                .Append((spline.SkewEnd ?? 0.0).ToString("R")).Append(';');
                        }
                    }
                }
            }
            return text != null ? text.ToString() : string.Empty;
        }

        /// <summary>Gives the materials of a tile a hole mask, a new one, or none.</summary>
        private void ApplyHoles(long key, List<MeshRenderer> renderers, OmsiTerrainHoleMask mask)
        {
            if (holeTextures.TryGetValue(key, out var old))
            {
                holeTextures.Remove(key);
                owned.Remove(old);
                Destroy(old);
            }
            var texture = mask != null ? UploadHoles(mask) : null;
            if (texture != null)
                holeTextures[key] = texture;
            foreach (var meshRenderer in renderers)
            {
                if (meshRenderer == null)
                    continue;
                var material = meshRenderer.sharedMaterial;
                // The base material is shared by all tiles; a tile that gets holes needs its own copy.
                if (texture != null && layerMaterials.TryGetValue(0, out var baseMaterial) && material == baseMaterial)
                {
                    material = new Material(baseMaterial);
                    owned.Add(material);
                    holeBaseMaterials.Add(material);
                    meshRenderer.sharedMaterial = material;
                }
                if (texture != null)
                    SetHoles(material, texture);
                else
                    material.SetFloat("_UseHoles", 0f);
            }
        }

        /// <summary>Removes the ground of the previous map.</summary>
        public void Clear()
        {
            generation++;
            terrainRefreshGeneration++;
            terrainRefreshTask = null;
            pendingTerrainPaths.Clear();
            terrainUploads.Clear();
            terrainWaterRefresh = false;
            pendingLayerTextures.Clear();
            ParsedTerrain = null;
            masksWantedValue = false;
            loading = null;
            pending = null;
            pendingTile = 0;
            pendingTileGroundBuilt = false;
            pendingSplineBatch = 0;
            if (groundRoot != null)
                Destroy(groundRoot.gameObject);
            groundRoot = null;
            foreach (var key in new List<long>(imagerySurfaces.Keys))
                RemoveImagerySurface(key);
            ClearContours();
            RefreshWater(null);
            foreach (var item in owned)
                Destroy(item);
            owned.Clear();
            layerMaterials.Clear();
            holeBaseMaterials.Clear();
            tileMaterials.Clear();
            duplicateGroundSurfaces.Clear();
            holeTextures.Clear();
            holes = null;
            holeRefreshGeneration++;
            holeRefreshTask = null;
            holeUploads.Clear();
            splineUploads = null;
            pendingHoleTiles = null;
            splineRefreshGeneration++;
            splineRefreshTask = null;
            pendingSplineTiles.Clear();
            foreach (var state in tileStates.Values)
                foreach (var resource in state.MaskResources)
                    Destroy(resource);
            tileStates.Clear();
            tileInVisibilityRange.Clear();
            decodedMasks.Clear();
            maskTask = null;
            maskProbeTask = null;
            pendingMaskProbes.Clear();
            maskSource = null;
            nextMaskCheck = 0f;
            maskProblems.Clear();
            SplineLineKinds = new Dictionary<string, OmsiSplineLineKind>();
            splineMaterials.Clear();
            terrains.Clear();
            TerrainVersion++;
            tileSplineObjects.Clear();
            queuedSplineTiles.Clear();
            queuedTerrainTiles.Clear();
            refreshProfiles = null;
            holeSummary = null;
            holeProfilesStale = false;
            queuedHoleRefresh = false;
            refreshTextures.Clear();
        }

        private static void Queue(List<OmsiTileSummary> queue, IEnumerable<OmsiTileSummary> tiles)
        {
            foreach (var tile in tiles)
                if (tile != null && !queue.Contains(tile))
                    queue.Add(tile);
        }

        /// <summary>Builds what changed while the ground was loading.</summary>
        private void RunQueuedRefreshes()
        {
            if (queuedTerrainTiles.Count > 0)
            {
                var terrain = new List<OmsiTileSummary>(queuedTerrainTiles);
                queuedTerrainTiles.Clear();
                RefreshTerrain(terrain);
            }
            if (holeProfilesStale)
            {
                ReplaceProfileCatalogs();
            }
            if (queuedSplineTiles.Count > 0)
            {
                var splines = new List<OmsiTileSummary>(queuedSplineTiles);
                queuedSplineTiles.Clear();
                RefreshSplines(splines);
            }
            if (holeProfilesStale)
            {
                queuedHoleRefresh = false;
                RecutHolesWithFreshProfiles(false);
            }
            else if (queuedHoleRefresh)
            {
                queuedHoleRefresh = false;
                RefreshTerrainHoles(holeSummary);
            }
        }

        /// <summary>
        /// Updates the ground mesh of touched tiles directly from in-memory terrain data during an interactive brush
        /// stroke, avoiding disk round-trips, water teardown, and object placement rebuilds until the stroke finishes.
        /// </summary>
        public void ApplyLiveTerrain(IEnumerable<KeyValuePair<OmsiTileSummary, OmsiTerrain>> updates)
        {
            if (updates == null || groundRoot == null || loading != null || pending != null)
                return;
            var size = (float)tileSize;
            var any = false;
            foreach (var pair in updates)
            {
                var tile = pair.Key;
                var terrain = pair.Value;
                if (tile == null || terrain == null)
                    continue;
                var key = TileKey(tile.X, tile.Y);
                if (!tileStates.TryGetValue(key, out var state))
                    continue;
                terrain.TryGetRange(out _, out _);
                terrains[key] = terrain;
                var geometry = BuildTerrainGeometry(terrain, size);
                if (state.Mesh != null && state.Mesh != tileMesh)
                {
                    state.Mesh.vertices = geometry.Vertices;
                    state.Mesh.normals = geometry.Normals;
                    state.Mesh.bounds = geometry.Bounds;
                }
                else
                {
                    var mesh = CreateTerrainMesh(geometry);
                    owned.Add(mesh);
                    if (tileMaterials.TryGetValue(key, out var renderers))
                        foreach (var meshRenderer in renderers)
                            if (meshRenderer != null)
                                meshRenderer.GetComponent<MeshFilter>().sharedMesh = mesh;
                    foreach (var layer in state.MaskLayers)
                        if (layer != null)
                            layer.GetComponent<MeshFilter>().sharedMesh = mesh;
                    if (imagerySurfaces.TryGetValue(key, out var overlay) && overlay != null)
                        overlay.GetComponent<MeshFilter>().sharedMesh = mesh;
                    state.Mesh = mesh;
                    EnsureContourSurface(state);
                }
                any = true;
            }
            if (any)
                TerrainVersion++;
        }

        /// <summary>
        /// Reads the terrain of some tiles again, after roads fitted it, and gives their ground and mask layers the new
        /// surface. Holes follow with <see cref="RefreshTerrainHoles"/>.
        /// </summary>
        public void RefreshTerrain(IEnumerable<OmsiTileSummary> tiles)
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.TerrainRefresh))
            {
                if (tiles == null)
                    return;
                if (groundRoot == null || maskSource == null || loading != null || pending != null)
                {
                    Queue(queuedTerrainTiles, tiles);
                    return;
                }
                foreach (var tile in tiles)
                    if (tile != null && tileStates.ContainsKey(TileKey(tile.X, tile.Y)))
                        pendingTerrainPaths[TileKey(tile.X, tile.Y)] = OmsiRelativePath.Normalize(tile.FileName) + ".terrain";
                terrainRefreshGeneration++;
                StartTerrainRefresh();
            }
        }

        private void StartTerrainRefresh()
        {
            if (pendingTerrainPaths.Count == 0 || terrainRefreshTask != null)
                return;
            var paths = new Dictionary<long, string>(pendingTerrainPaths);
            var source = maskSource;
            var size = (float)tileSize;
            var version = terrainRefreshGeneration;
            var writeCount = (source as OmsiMapWorkspace)?.WriteCount ?? 0;
            terrainUploads.Clear();
            terrainRefreshTask = Task.Run(() =>
            {
                var result = new TerrainRefreshResult { Generation = version, WriteCount = writeCount };
                foreach (var pair in paths)
                {
                    try
                    {
                        var terrain = source.FileExists(pair.Value) ? OmsiTerrain.Parse(source.ReadAllBytes(pair.Value)) : null;
                        terrain?.TryGetRange(out _, out _);
                        result.Terrains[pair.Key] = terrain;
                        result.Geometry[pair.Key] = terrain != null ? BuildTerrainGeometry(terrain, size) : null;
                    }
                    catch (Exception exception) when (exception is IOException || exception is InvalidDataException || exception is UnauthorizedAccessException)
                    {
                        result.Problems.Add(pair.Value + ": " + exception.Message);
                    }
                }
                return result;
            });
        }

        private void UpdateTerrainRefresh(System.Diagnostics.Stopwatch watch)
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.TerrainRefresh))
            {
                if (terrainRefreshTask != null && terrainRefreshTask.IsCompleted)
                {
                    var task = terrainRefreshTask;
                    terrainRefreshTask = null;
                    if (task.IsFaulted)
                    {
                        Debug.LogException(task.Exception);
                        pendingTerrainPaths.Clear();
                    }
                    else if (task.Result.Generation == terrainRefreshGeneration)
                    {
                        var result = task.Result;
                        if (result.WriteCount != ((maskSource as OmsiMapWorkspace)?.WriteCount ?? 0))
                        {
                            StartTerrainRefresh();
                            return;
                        }
                        foreach (var pair in result.Terrains)
                            if (pair.Value != null)
                                terrains[pair.Key] = pair.Value;
                            else
                                terrains.Remove(pair.Key);
                        TerrainVersion++;
                        TerrainParsed?.Invoke(result.Terrains);
                        foreach (var pair in result.Geometry)
                            terrainUploads.Enqueue(pair);
                        if (result.Problems.Count > 0)
                            Debug.LogWarning(string.Join("\n", result.Problems));
                        terrainWaterRefresh = true;
                    }
                    else
                    {
                        StartTerrainRefresh();
                    }
                }
                while (terrainUploads.Count > 0 && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
                {
                    var pair = terrainUploads.Dequeue();
                    if (!tileStates.TryGetValue(pair.Key, out var state))
                        continue;
                    var mesh = pair.Value != null ? CreateTerrainMesh(pair.Value) : tileMesh;
                    if (mesh != tileMesh)
                        owned.Add(mesh);
                    if (tileMaterials.TryGetValue(pair.Key, out var renderers))
                        foreach (var meshRenderer in renderers)
                            if (meshRenderer != null)
                                meshRenderer.GetComponent<MeshFilter>().sharedMesh = mesh;
                    foreach (var layer in state.MaskLayers)
                        if (layer != null)
                            layer.GetComponent<MeshFilter>().sharedMesh = mesh;
                    if (imagerySurfaces.TryGetValue(pair.Key, out var overlay) && overlay != null)
                        overlay.GetComponent<MeshFilter>().sharedMesh = mesh;
                    if (state.Mesh != null && state.Mesh != tileMesh)
                    {
                        owned.Remove(state.Mesh);
                        Destroy(state.Mesh);
                    }
                    state.Mesh = mesh;
                    EnsureContourSurface(state);
                }
                if (terrainWaterRefresh && terrainUploads.Count == 0 && terrainRefreshTask == null)
                {
                    terrainWaterRefresh = false;
                    pendingTerrainPaths.Clear();
                    if (waterSummary != null)
                        RefreshWater(waterSummary);
                }
            }
        }

        /// <summary>
        /// Reads the spline profiles again and builds the surfaces of some tiles anew, after a road type they use was
        /// changed (ADR 049).
        /// </summary>
        public bool RefreshProfiles(IEnumerable<OmsiTileSummary> tiles)
        {
            ReplaceProfileCatalogs();
            var drawn = RefreshSplines(tiles);
            // The hole catalog caches every profile it read, so the outline of a changed road type would stay old.
            if (!RecutHolesWithFreshProfiles(false))
                holeProfilesStale = true;
            return drawn;
        }

        private void ReplaceProfileCatalogs()
        {
            // In-flight workers keep their catalog; an old read must not repopulate the new cache.
            refreshProfiles = string.IsNullOrEmpty(loadedInstallationRoot)
                ? null : new OmsiSplineProfileCatalog(loadedInstallationRoot);
            if (holes != null)
                holes.Profiles = refreshProfiles;
        }

        /// <summary>
        /// Drops the cached profiles of the terrain holes and cuts the holes again from the files as they are now.
        /// Returns false when that is not possible yet (still loading, or no summary known); the caller then keeps
        /// the request until the ground is loaded.
        /// </summary>
        private bool RecutHolesWithFreshProfiles(bool clearProfiles = true)
        {
            if (holes == null || holeSummary == null || loading != null || pending != null || string.IsNullOrEmpty(loadedInstallationRoot))
                return false;
            if (clearProfiles)
                ReplaceProfileCatalogs();
            if (holes.Profiles == null)
                holes.Profiles = refreshProfiles ?? new OmsiSplineProfileCatalog(loadedInstallationRoot);
            holes.TileSignatures.Clear();
            holeProfilesStale = false;
            RefreshTerrainHoles(holeSummary);
            return true;
        }

        /// <summary>
        /// Builds the spline surfaces of some tiles again from their current splines, after roads were built, deleted,
        /// undone or redone. Other tiles stay as they are. While the map is still loading, the load reads the new state.
        /// </summary>
        /// <returns>False when the ground is still loading; the tiles are then built again once it is done.</returns>
        public bool RefreshSplines(IEnumerable<OmsiTileSummary> tiles)
        {
            if (tiles == null)
                return true;
            if (groundRoot == null || loading != null || pending != null || string.IsNullOrEmpty(loadedInstallationRoot))
            {
                Queue(queuedSplineTiles, tiles);
                return false;
            }

            TryApplyCompletedSplineRefresh();

            var targetTiles = new List<OmsiTileSummary>();
            foreach (var tile in tiles)
                if (tile != null && tile.IsAvailable)
                    targetTiles.Add(tile);
            if (targetTiles.Count == 0)
                return true;

            refreshProfiles = refreshProfiles ?? new OmsiSplineProfileCatalog(loadedInstallationRoot);
            // Object files may have been rewritten (a road piece built again), so their connection points are read anew for each refresh.
            refreshJunctions = null;
            var existingMaterialKeys = new HashSet<string>(splineMaterials.Keys, StringComparer.OrdinalIgnoreCase);

            // Fast synchronous path: every profile and spline material is already cached, so no disk read or image decode happens.
            var splineCount = 0;
            foreach (var tile in targetTiles)
                splineCount += tile.Splines.Count;
            if (splineRefreshTask == null && splineUploads == null && targetTiles.Count <= 2 && splineCount <= 64 && AreSplineTilesCached(targetTiles))
            {
                var data = new GroundData();
                var result = new SplineRefreshResult { Generation = ++splineRefreshGeneration };
                foreach (var tile in targetTiles)
                {
                    var tileData = new TileData { X = tile.X, Y = tile.Y };
                    var nearby = NearbyConnectionPoints(tile);
                    AddSplines(tileData, tile.Splines.ToArray(), refreshProfiles, loadedInstallationRoot, data, nearby, existingMaterialKeys);
                    result.Tiles.Add(tileData);
                    pendingSplineTiles[TileKey(tile.X, tile.Y)] = tile;
                }
                foreach (var pair in data.SplineTextures)
                    result.Textures[pair.Key] = pair.Value;
                foreach (var pair in data.LineKinds)
                    result.LineKinds[pair.Key] = pair.Value;
                result.Problems.AddRange(data.Problems);
                ApplySplineRefreshResult(result);
                return true;
            }

            // Async fallback path: coalesces with any still-pending tiles and reads uncached profiles/textures off the main thread.
            foreach (var tile in targetTiles)
                pendingSplineTiles[TileKey(tile.X, tile.Y)] = tile;
            var snapshot = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>>(pendingSplineTiles.Count);
            var pendingKeys = new HashSet<long>();
            foreach (var tile in pendingSplineTiles.Values)
            {
                snapshot.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>(tile, tile.Splines.ConvertAll(MapObjectRenderer.SnapshotRecord).ToArray()));
                pendingKeys.Add(TileKey(tile.X, tile.Y));
            }
            var nearbyPlacements = new List<OmsiHolePlacement>();
            if (holeSummary != null)
            {
                var neighborhood = ExpandNeighborhood(pendingKeys);
                foreach (var other in holeSummary.Tiles)
                    if (neighborhood.Contains(TileKey(other.X, other.Y)))
                        foreach (var item in other.Objects)
                            nearbyPlacements.Add(Placement(other, item));
            }
            var cachedTextures = new Dictionary<string, SplineTextureData>(refreshTextures, StringComparer.OrdinalIgnoreCase);
            var gen = ++splineRefreshGeneration;
            splineUploads = null;
            var profiles = refreshProfiles;
            var root = loadedInstallationRoot;
            var size = tileSize;
            splineRefreshTask = Task.Run(() => BuildSplineRefresh(gen, snapshot, nearbyPlacements, profiles, root, size, existingMaterialKeys, cachedTextures));
            return true;
        }

        private bool AreSplineTilesCached(List<OmsiTileSummary> tiles)
        {
            if (refreshProfiles == null)
                return false;
            var checkedProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tile in tiles)
            {
                foreach (var spline in tile.Splines)
                {
                    if (string.IsNullOrWhiteSpace(spline.AssetPath) || !checkedProfiles.Add(spline.AssetPath))
                        continue;
                    if (!refreshProfiles.TryGetCached(spline.AssetPath, out var profile))
                        return false;
                    if (profile == null || profile.EditorOnly)
                        continue;
                    foreach (var strip in profile.Strips)
                    {
                        if (strip.TextureIndex < 0 || strip.TextureIndex >= profile.Textures.Count)
                            continue;
                        if (!splineMaterials.ContainsKey(SplineTextureKey(profile.Textures[strip.TextureIndex])))
                            return false;
                    }
                }
            }
            return true;
        }

        private static SplineRefreshResult BuildSplineRefresh(int generation, List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>> snapshot,
            List<OmsiHolePlacement> nearbyPlacements, OmsiSplineProfileCatalog profiles, string installationRoot, double tileSize,
            HashSet<string> existingMaterialKeys, Dictionary<string, SplineTextureData> cachedTextures)
        {
            var connections = ConnectionPointsOf(nearbyPlacements, snapshot, installationRoot, tileSize);
            var data = new GroundData();
            foreach (var pair in cachedTextures)
                data.SplineTextures[pair.Key] = pair.Value;
            var result = new SplineRefreshResult { Generation = generation };
            foreach (var pair in snapshot)
            {
                var tileData = new TileData { X = pair.Key.X, Y = pair.Key.Y };
                AddSplines(tileData, pair.Value, profiles, installationRoot, data, connections, existingMaterialKeys);
                result.Tiles.Add(tileData);
            }
            foreach (var pair in data.SplineTextures)
                result.Textures[pair.Key] = pair.Value;
            foreach (var pair in data.LineKinds)
                result.LineKinds[pair.Key] = pair.Value;
            result.Problems.AddRange(data.Problems);
            return result;
        }

        private void TryApplyCompletedSplineRefresh()
        {
            if (splineRefreshTask == null || !splineRefreshTask.IsCompleted)
                return;
            var task = splineRefreshTask;
            splineRefreshTask = null;
            if (task.IsFaulted)
            {
                Debug.LogException(task.Exception);
                pendingSplineTiles.Clear();
                return;
            }
            ApplySplineRefreshResult(task.Result);
        }

        private void ApplySplineRefreshResult(SplineRefreshResult result)
        {
            if (result == null || result.Generation != splineRefreshGeneration || groundRoot == null)
                return;
            splineUploads = result;
            refreshSplineTile = 0;
            refreshSplineBatch = 0;
            refreshSplineCleared = false;
            foreach (var pair in result.Textures)
                refreshTextures[pair.Key] = pair.Value;
            MergeSplineLineKinds(result.LineKinds);
            var profileProblems = refreshProfiles != null ? refreshProfiles.SnapshotProblems() : Array.Empty<string>();
            if (result.Problems.Count > 0 || profileProblems.Count > 0)
                Debug.LogWarning("Splines drawn again with problems:\n" + string.Join("\n", result.Problems) + "\n" + string.Join("\n", profileProblems));
        }

        private void MergeSplineLineKinds(Dictionary<string, OmsiSplineLineKind> additions)
        {
            if (additions == null || additions.Count == 0)
                return;
            var kinds = new Dictionary<string, OmsiSplineLineKind>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in SplineLineKinds)
                kinds[pair.Key] = pair.Value;
            foreach (var pair in additions)
                kinds[pair.Key] = pair.Value;
            SplineLineKinds = kinds;
        }

        /// <summary>
        /// Switches between the map from straight above and the 3D view. In 3D the ground writes depth, so hills hide what
        /// lies behind them; from above it does not, so roads in cuttings stay visible.
        /// </summary>
        public bool ThreeDimensional
        {
            get => threeDimensional;
            set
            {
                threeDimensional = value;
                if (layerMaterials.TryGetValue(0, out var baseMaterial))
                    baseMaterial.SetFloat("_DepthWrite", value ? 1f : 0f);
                foreach (var material in holeBaseMaterials)
                    material.SetFloat("_DepthWrite", value ? 1f : 0f);
            }
        }

        /// <summary>Counts the changes to the terrain <see cref="HeightAt"/> reads, so a view keeping heights knows when to take them anew.</summary>
        public int TerrainVersion { get; private set; }

        /// <summary>Terrain height at map-relative metres; 0 where no terrain was read.</summary>
        public float HeightAt(Vector2 mapPosition)
        {
            if (tileSize <= 0)
                return 0f;
            var worldX = mapPosition.x + originX;
            var worldY = mapPosition.y + originY;
            var tileX = (int)Math.Floor(worldX / tileSize);
            var tileY = (int)Math.Floor(worldY / tileSize);
            return terrains.TryGetValue(TileKey(tileX, tileY), out var terrain)
                ? (float)terrain.HeightAt(worldX - tileX * tileSize, worldY - tileY * tileSize, tileSize)
                : 0f;
        }

        /// <summary>Like <see cref="TryHeightAt"/> using double-precision world coordinates directly.</summary>
        public bool TryWorldHeightAt(double worldX, double worldY, out double height)
        {
            height = 0.0;
            if (tileSize <= 0.0)
                return false;
            var tileX = (int)Math.Floor(worldX / tileSize);
            var tileY = (int)Math.Floor(worldY / tileSize);
            if (!terrains.TryGetValue(TileKey(tileX, tileY), out var terrain) || terrain == null)
                return false;
            height = terrain.HeightAt(worldX - tileX * tileSize, worldY - tileY * tileSize, tileSize);
            return true;
        }

        /// <summary>Like <see cref="HeightAt"/>, but false where no terrain was read (outside the tiles or on a tile without terrain).</summary>
        public bool TryHeightAt(Vector2 mapPosition, out float height)
        {
            height = 0f;
            if (tileSize <= 0)
                return false;
            var worldX = mapPosition.x + originX;
            var worldY = mapPosition.y + originY;
            var tileX = (int)Math.Floor(worldX / tileSize);
            var tileY = (int)Math.Floor(worldY / tileSize);
            if (!terrains.TryGetValue(TileKey(tileX, tileY), out var terrain))
                return false;
            height = (float)terrain.HeightAt(worldX - tileX * tileSize, worldY - tileY * tileSize, tileSize);
            return true;
        }

        private static long TileKey(int x, int y)
        {
            return ((long)x << 32) ^ (uint)y;
        }

        /// <summary>Limits tile surfaces to the window without changing layer toggles or terrain sampling.</summary>
        public void SetVisibilityWindow(TileVisibilityWindow window)
        {
            if (visibilityWindow == window)
                return;
            visibilityWindow = window;

            foreach (var key in tileStates.Keys)
                UpdateTileVisibility(key);
            // Water and refreshed splines can exist before or without a ground tile state.
            foreach (var key in waterSurfaces.Keys)
                UpdateTileVisibility(key);
            foreach (var key in tileSplineObjects.Keys)
                UpdateTileVisibility(key);

            nextMaskCheck = 0f;
        }

        private bool IsTileVisible(int x, int y)
        {
            return visibilityWindow.ContainsTile(x, y);
        }

        private void UpdateTileVisibility(long key)
        {
            var visible = IsTileVisible((int)(key >> 32), unchecked((int)key));
            if (!tileInVisibilityRange.TryGetValue(key, out var current) || current != visible)
                ApplyTileVisibility(key, visible);
        }

        private void ApplyTileVisibility(long key, bool visible)
        {
            tileInVisibilityRange[key] = visible;
            SetTileRenderersActive(tileMaterials, key, visible);
            SetTileRenderersActive(duplicateGroundSurfaces, key, visible);
            if (tileSplineObjects.TryGetValue(key, out var splines))
                foreach (var item in splines)
                    SetTileSurfaceActive(item, visible);
            if (waterSurfaces.TryGetValue(key, out var water))
                foreach (var surface in water)
                    SetTileSurfaceActive(surface, visible);
            if (imagerySurfaces.TryGetValue(key, out var imagery) && imagery != null)
                SetTileSurfaceActive(imagery.gameObject, visible);
            SetTileRenderersActive(duplicateImagerySurfaces, key, visible);
            if (contourSurfaces.TryGetValue(key, out var contour) && contour != null)
                SetTileSurfaceActive(contour.gameObject, visible);
        }

        private static void SetTileRenderersActive(Dictionary<long, List<MeshRenderer>> surfaces, long key, bool visible)
        {
            if (surfaces.TryGetValue(key, out var renderers))
                foreach (var renderer in renderers)
                    if (renderer != null)
                        SetTileSurfaceActive(renderer.gameObject, visible);
        }

        private static void SetTileSurfaceActive(GameObject surface, bool visible)
        {
            if (surface != null && surface.activeSelf != visible)
                surface.SetActive(visible);
        }

        private static List<MeshRenderer> DuplicateSurfacesFor(Dictionary<long, List<MeshRenderer>> surfaces, long key)
        {
            if (!surfaces.TryGetValue(key, out var renderers))
            {
                renderers = new List<MeshRenderer>();
                surfaces.Add(key, renderers);
            }
            return renderers;
        }

        /// <summary>
        /// Places a perspective camera for the 3D view, looking at <paramref name="target"/> from
        /// <paramref name="distance"/> metres, turned by <paramref name="yawDegrees"/> clockwise from north and tilted
        /// down by <paramref name="pitchDegrees"/>.
        /// </summary>
        public void SetOrbitView(Rect screenRect, Vector3 target, float yawDegrees, float pitchDegrees, float distance)
        {
            if (groundCamera == null)
                return;
            var valid = screenRect.width >= 1f && screenRect.height >= 1f && distance > 0f;
            groundCamera.enabled = valid;
            if (!valid)
                return;
            groundCamera.orthographic = false;
            groundCamera.fieldOfView = OrbitFieldOfView;
            groundCamera.nearClipPlane = 0.5f;
            groundCamera.farClipPlane = 20000f;
            groundCamera.backgroundColor = SkyColour;
            groundCamera.pixelRect = screenRect;
            if (viewCenter != new Vector2(target.x, target.z) || !viewIsOrbit || orbitDistance != distance)
                nextMaskCheck = 0f;
            viewCenter = new Vector2(target.x, target.z);
            orbitDistance = distance;
            viewIsOrbit = true;
            hasViewForMasks = true;
            SetViewScale(2.0 * distance * Math.Tan(OrbitFieldOfView * 0.5 * Math.PI / 180.0) / screenRect.height);
            var rotation = Quaternion.Euler(pitchDegrees, yawDegrees, 0f);
            groundCamera.transform.SetPositionAndRotation(target - rotation * Vector3.forward * distance, rotation);
        }

        /// <summary>
        /// Places the camera so that the ground lines up with the map view.
        /// </summary>
        /// <param name="screenRect">The map view in screen pixels, origin at the bottom left.</param>
        /// <param name="center">Map-relative metres at the centre of the view.</param>
        /// <param name="viewHeightMeters">Metres shown from the bottom to the top of the view.</param>
        public void SetView(Rect screenRect, Vector2 center, float viewHeightMeters)
        {
            if (groundCamera == null)
                return;
            var valid = screenRect.width >= 1f && screenRect.height >= 1f && viewHeightMeters > 0f;
            groundCamera.enabled = valid;
            if (!valid)
                return;
            groundCamera.orthographic = true;
            groundCamera.nearClipPlane = 1f;
            groundCamera.farClipPlane = CameraHeight * 2f;
            groundCamera.backgroundColor = MapBackgroundColour;
            groundCamera.pixelRect = screenRect;
            groundCamera.orthographicSize = viewHeightMeters * 0.5f;
            if (viewCenter != center || viewIsOrbit || viewHalfSize.y != viewHeightMeters * 0.5f)
                nextMaskCheck = 0f;
            viewCenter = center;
            viewHalfSize = new Vector2(viewHeightMeters * 0.5f * screenRect.width / screenRect.height, viewHeightMeters * 0.5f);
            viewIsOrbit = false;
            hasViewForMasks = true;
            SetViewScale(viewHeightMeters / screenRect.height);
            groundCamera.transform.SetPositionAndRotation(new Vector3(center.x, CameraHeight, center.y), Quaternion.Euler(90f, 0f, 0f));
        }

        private void Update()
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundUpdate))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundContours))
                    UpdateContours(watch);
                if (loading != null && loading.IsCompleted)
                {
                    var task = loading;
                    loading = null;
                    if (loadingGeneration != generation)
                        return;
                    if (task.IsFaulted)
                    {
                        var message = task.Exception?.GetBaseException().Message;
                        Debug.LogException(task.Exception);
                        Loaded?.Invoke(Loc.T("world.ground.failed", ("reason", message ?? string.Empty)));
                        return;
                    }
                    pending = task.Result;
                    pendingTile = 0;
                    pendingTileGroundBuilt = false;
                    pendingSplineBatch = 0;
                    holes = pending.Holes;
                    SplineLineKinds = pending.LineKinds;
                    BeginBuild(pending);
                }

                if (pending != null)
                {
                    ContinueWater(watch);
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundMeshBuild))
                        ContinueBuild(watch);
                }
                else
                {
                    UpdateTerrainRefresh(watch);
                    TryApplyCompletedHoleRefresh();
                    TryApplyCompletedSplineRefresh();
                    ContinueRefreshUploads(watch);
                    ContinueWater(watch);
                    using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundMaskUpload))
                        UpdateMasks(watch);
                }
            }
        }

        /// <summary>
        /// Reads the masks of tiles near the view in the background, uploads finished ones within the frame budget and
        /// drops masks of tiles long out of view once too many are loaded.
        /// </summary>
        private void UpdateMasks(System.Diagnostics.Stopwatch watch)
        {
            UpdateMaskProbes();
            if (maskTask != null && maskTask.IsCompleted)
            {
                var task = maskTask;
                maskTask = null;
                if (task.IsFaulted)
                    Debug.LogException(task.Exception);
                else
                    foreach (var decoded in task.Result)
                    {
                        decodedMasks.Enqueue(decoded);
                    }
                lock (maskProblems)
                {
                    if (maskProblems.Count > 0)
                        Debug.LogWarning("Ground masks could not be read:\n" + string.Join("\n", maskProblems));
                    maskProblems.Clear();
                }
            }

            while (decodedMasks.Count > 0 && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
                AddMaskLayers(decodedMasks.Dequeue());

            if (Time.unscaledTime < nextMaskCheck || maskTask != null || maskSource == null)
                return;
            nextMaskCheck = Time.unscaledTime + 0.2f;
            var wanted = WantedMaskTiles();
            masksWantedValue = wanted.Exists(state => !state.MasksLoaded && state.MaskPaths.Count > 0);
            foreach (var state in wanted)
                state.LastWanted = Time.unscaledTime;
            var toRead = wanted.FindAll(state => !state.MasksLoaded && !state.MasksLoading && state.MaskPaths.Count > 0);
            if (toRead.Count > MaskTilesPerTask)
                toRead.RemoveRange(MaskTilesPerTask, toRead.Count - MaskTilesPerTask);
            if (toRead.Count > 0)
            {
                var requests = new List<MaskProbeResult>();
                foreach (var state in toRead)
                {
                    state.MasksLoading = true;
                    state.RequestedVersion = state.MaskVersion;
                    requests.Add(new MaskProbeResult { Key = state.Key, Version = state.MaskVersion, Paths = new List<KeyValuePair<int, string>>(state.MaskPaths) });
                }
                var source = maskSource;
                var problems = maskProblems;
                maskTask = Task.Run(() => DecodeMasks(requests, source, problems));
            }
            DropFarMasks(wanted);
        }

        /// <summary>True when a tile in view still waits for its masks.</summary>
        private bool masksWantedValue;

        private bool MasksWanted()
        {
            return masksWantedValue;
        }

        /// <summary>
        /// Tiles near the view, nearest first and at most <see cref="MaximumMaskTiles"/>: from above those the view shows
        /// plus a tile around it, unless the view is so far out that masks would not show; in 3D those within a few times
        /// the camera's distance of the point it looks at.
        /// </summary>
        private List<TileState> WantedMaskTiles()
        {
            var wanted = new List<TileState>();
            if (!hasViewForMasks || tileStates.Count == 0 || !groundVisible)
                return wanted;
            var size = (float)tileSize;
            float halfWidth, halfHeight;
            if (viewIsOrbit)
            {
                halfWidth = halfHeight = Mathf.Min(orbitDistance * 4f, 4000f) + size;
            }
            else
            {
                if (viewHalfSize.y * 2f > MaskViewMeters)
                    return wanted;
                halfWidth = viewHalfSize.x + size;
                halfHeight = viewHalfSize.y + size;
            }
            foreach (var state in tileStates.Values)
            {
                if (!IsTileVisible(state.X, state.Y))
                    continue;
                var centerX = state.Position.x + size * 0.5f;
                var centerY = state.Position.z + size * 0.5f;
                if (Mathf.Abs(centerX - viewCenter.x) <= halfWidth + size * 0.5f && Mathf.Abs(centerY - viewCenter.y) <= halfHeight + size * 0.5f)
                    wanted.Add(state);
            }
            wanted.Sort((first, second) => DistanceToView(first, size).CompareTo(DistanceToView(second, size)));
            if (wanted.Count > MaximumMaskTiles)
                wanted.RemoveRange(MaximumMaskTiles, wanted.Count - MaximumMaskTiles);
            return wanted;
        }

        private float DistanceToView(TileState state, float size)
        {
            return (new Vector2(state.Position.x + size * 0.5f, state.Position.z + size * 0.5f) - viewCenter).sqrMagnitude;
        }

        /// <summary>Drops the masks of tiles out of view, those out of it longest first, until at most the maximum remain.</summary>
        private void DropFarMasks(List<TileState> wanted)
        {
            var loaded = new List<TileState>();
            foreach (var state in tileStates.Values)
                if (state.MasksLoaded)
                    loaded.Add(state);
            if (loaded.Count <= MaximumMaskTiles)
                return;
            var keep = new HashSet<TileState>(wanted);
            loaded.RemoveAll(keep.Contains);
            loaded.Sort((first, second) => first.LastWanted.CompareTo(second.LastWanted));
            var excess = loaded.Count + keep.Count - MaximumMaskTiles;
            for (var index = 0; index < excess && index < loaded.Count; index++)
                RemoveMaskLayers(loaded[index]);
        }

        private static List<DecodedMasks> DecodeMasks(List<MaskProbeResult> requests, IOmsiFileSource source,
            List<string> problems)
        {
            var result = new List<DecodedMasks>();
            foreach (var request in requests)
            {
                var decoded = new DecodedMasks { Key = request.Key, Version = request.Version };
                foreach (var pair in request.Paths)
                {
                    try
                    {
                        if (OmsiImageReader.TryDecode(source.ReadAllBytes(pair.Value), out var mask))
                        {
                            var rowBytes = mask.Width * mask.Channels;
                            var flipped = new byte[mask.Pixels.Length];
                            for (var row = 0; row < mask.Height; row++)
                                Buffer.BlockCopy(mask.Pixels, row * rowBytes, flipped, (mask.Height - 1 - row) * rowBytes, rowBytes);
                            decoded.Masks.Add(new KeyValuePair<int, OmsiImage>(pair.Key, new OmsiImage(mask.Width, mask.Height, mask.Channels, flipped)));
                        }
                    }
                    catch (Exception exception) when (exception is IOException || exception is InvalidDataException ||
                                                      exception is UnauthorizedAccessException)
                    {
                        lock (problems)
                            problems.Add(pair.Value + ": " + exception.Message);
                    }
                }
                result.Add(decoded);
            }
            return result;
        }

        /// <summary>Puts the decoded masks of a tile on the map as one layer each, with the tile's terrain holes.</summary>
        private void AddMaskLayers(DecodedMasks decoded)
        {
            if (!tileStates.TryGetValue(decoded.Key, out var state) || groundRoot == null)
                return;
            if (decoded.Version != state.MaskVersion)
                return;
            state.MasksLoading = false;
            // A stale or now-hidden result need not allocate any Unity resources.
            if (!IsTileVisible(state.X, state.Y))
                return;
            // A tile read again replaces its layers, so the old ones show until the new are there.
            if (state.MaskLayers.Count > 0)
                RemoveMaskLayers(state);
            state.MasksLoaded = true;
            tileMaterials.TryGetValue(state.Key, out var renderers);
            holeTextures.TryGetValue(state.Key, out var holeTexture);
            foreach (var pair in decoded.Masks)
            {
                if (!layerMaterials.TryGetValue(pair.Key, out var layerMaterial))
                    continue;
                var material = new Material(layerMaterial);
                var texture = UploadMask(pair.Value);
                material.SetTexture("_Mask", texture);
                if (holeTexture != null)
                    SetHoles(material, holeTexture);
                state.MaskResources.Add(material);
                state.MaskResources.Add(texture);
                state.MaskMaterialsByLayer[pair.Key] = material;
                state.MaskTexturesByLayer[pair.Key] = texture;
                var meshRenderer = AddQuad("Tile " + state.X + ", " + state.Y + " layer " + pair.Key, state.Position, material, state.Mesh);
                state.MaskLayers.Add(meshRenderer.gameObject);
                renderers?.Add(meshRenderer);
            }
        }

        private void RemoveMaskLayers(TileState state)
        {
            if (tileMaterials.TryGetValue(state.Key, out var renderers))
                renderers.RemoveAll(meshRenderer => meshRenderer == null || state.MaskLayers.Contains(meshRenderer.gameObject));
            foreach (var layer in state.MaskLayers)
                Destroy(layer);
            foreach (var resource in state.MaskResources)
                Destroy(resource);
            state.MaskLayers.Clear();
            state.MaskResources.Clear();
            state.MaskMaterialsByLayer.Clear();
            state.MaskTexturesByLayer.Clear();
            state.MasksLoaded = false;
        }

        /// <summary>
        /// Updates the mask textures of a tile directly from in-memory <see cref="OmsiGroundMask"/> data during an
        /// interactive paint stroke, avoiding disk round-trips and layer teardown.
        /// </summary>
        public void ApplyLiveMasks(OmsiTileSummary tile, IReadOnlyList<KeyValuePair<int, OmsiGroundMask>> masks)
        {
            if (tile == null || masks == null || masks.Count == 0 || groundRoot == null)
                return;
            var key = TileKey(tile.X, tile.Y);
            if (!tileStates.TryGetValue(key, out var state))
                return;
            state.MaskVersion++;
            state.MasksLoaded = true;
            state.MasksLoading = false;
            tileMaterials.TryGetValue(key, out var renderers);
            holeTextures.TryGetValue(key, out var holeTexture);
            for (var index = 0; index < masks.Count; index++)
            {
                var layerIndex = masks[index].Key;
                var mask = masks[index].Value;
                if (mask == null)
                    continue;
                var size = mask.Size;
                var flipped = new byte[size * size];
                for (var row = 0; row < size; row++)
                    Buffer.BlockCopy(mask.Alpha, row * size, flipped, (size - 1 - row) * size, size);

                if (state.MaskTexturesByLayer.TryGetValue(layerIndex, out var existingTexture) &&
                    existingTexture != null && existingTexture.width == size && existingTexture.height == size &&
                    existingTexture.format == TextureFormat.R8 && existingTexture.isReadable)
                {
                    existingTexture.SetPixelData(flipped, 0);
                    existingTexture.Apply(true, false);
                    continue;
                }

                var texture = new Texture2D(size, size, TextureFormat.R8, true)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    anisoLevel = 4
                };
                texture.SetPixelData(flipped, 0);
                texture.Apply(true, false);

                if (state.MaskMaterialsByLayer.TryGetValue(layerIndex, out var existingMaterial) && existingMaterial != null)
                {
                    existingMaterial.SetTexture("_Mask", texture);
                    if (existingTexture != null)
                    {
                        state.MaskResources.Remove(existingTexture);
                        Destroy(existingTexture);
                    }
                    state.MaskResources.Add(texture);
                    state.MaskTexturesByLayer[layerIndex] = texture;
                    continue;
                }

                if (!layerMaterials.TryGetValue(layerIndex, out var layerMaterial))
                {
                    Destroy(texture);
                    continue;
                }
                var material = new Material(layerMaterial);
                material.SetTexture("_Mask", texture);
                if (holeTexture != null)
                    SetHoles(material, holeTexture);
                state.MaskResources.Add(material);
                state.MaskResources.Add(texture);
                state.MaskMaterialsByLayer[layerIndex] = material;
                state.MaskTexturesByLayer[layerIndex] = texture;
                var meshRenderer = AddQuad("Tile " + state.X + ", " + state.Y + " layer " + layerIndex, state.Position, material, state.Mesh);
                state.MaskLayers.Add(meshRenderer.gameObject);
                renderers?.Add(meshRenderer);
            }
        }

        /// <summary>A mask as a texture with mipmaps that its tile owns, so it can be dropped with the tile's masks.</summary>
        private Texture2D UploadMask(OmsiImage image)
        {
            var format = image.Channels == 1 ? TextureFormat.R8 : TextureFormat.RGBA32;
            var texture = new Texture2D(image.Width, image.Height, format, true)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            texture.SetPixelData(image.Pixels, 0);
            texture.Apply(true, true);
            return texture;
        }

        private static GroundData Read(List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>> tiles, List<OmsiHolePlacement> placements,
            IOmsiFileSource source, string globalConfigRelativePath, string installationRoot, double tileSize,
            OmsiSplineProfileCatalog profiles, Func<OmsiSplineRecord, bool> fitted, GroundReadProgress progress = null)
        {
            var data = new GroundData();
            var images = new Dictionary<string, PreparedGroundImage>(StringComparer.OrdinalIgnoreCase);
            var definitions = OmsiGroundTextures.Read(source, globalConfigRelativePath);
            if (progress != null)
                System.Threading.Volatile.Write(ref progress.TotalTextures, definitions.Count);
            foreach (var definition in definitions)
            {
                data.Layers.Add(new LayerData
                {
                    Definition = definition,
                    Texture = ReadInstallationImage(installationRoot, definition.TexturePath, images, data.Problems),
                    Detail = ReadInstallationImage(installationRoot, definition.DetailTexturePath, images, data.Problems)
                });
                if (progress != null)
                    System.Threading.Interlocked.Increment(ref progress.CompletedTextures);
            }

            profiles = profiles ?? new OmsiSplineProfileCatalog(installationRoot);
            // Spline ends on a road piece's or junction's connection point stay open; only true open ends get an end face.
            var connections = ConnectionPointsOf(placements, tiles, installationRoot, tileSize);
            foreach (var pair in tiles)
            {
                var tile = pair.Key;
                if (!tile.IsAvailable)
                {
                    if (progress != null)
                        System.Threading.Interlocked.Increment(ref progress.CompletedTiles);
                    continue;
                }
                var tileData = new TileData { X = tile.X, Y = tile.Y };
                var terrainPath = OmsiRelativePath.Normalize(tile.FileName) + ".terrain";
                try
                {
                    if (source.FileExists(terrainPath))
                    {
                        tileData.Terrain = OmsiTerrain.Parse(source.ReadAllBytes(terrainPath));
                        tileData.Terrain.TryGetRange(out _, out _);
                        tileData.Geometry = BuildTerrainGeometry(tileData.Terrain, (float)tileSize);
                    }
                }
                catch (InvalidDataException exception)
                {
                    data.Problems.Add(terrainPath + ": " + exception.Message);
                }
                // Masks are only listed here; they are read when their tile comes into view.
                foreach (var layer in data.Layers)
                {
                    if (!layer.Definition.HasMask)
                        continue;
                    var maskPath = layer.Definition.MaskPath(tile.FileName);
                    if (source.FileExists(maskPath))
                        tileData.MaskPaths.Add(new KeyValuePair<int, string>(layer.Definition.Index, maskPath));
                }
                AddSplines(tileData, pair.Value, profiles, installationRoot, data, connections);
                data.Tiles.Add(tileData);
                if (progress != null)
                    System.Threading.Interlocked.Increment(ref progress.CompletedTiles);
            }
            AddTerrainHoles(data, tiles, placements, profiles, installationRoot, tileSize, fitted);
            data.Problems.AddRange(profiles.SnapshotProblems());
            return data;
        }

        private static string SplineTextureKey(OmsiSplineTexture texture)
        {
            return texture.Path + (texture.UsesAlpha ? "|alpha" : string.Empty);
        }

        /// <summary>Extrudes the splines of a tile and gathers their surfaces by texture.</summary>
        private static void AddSplines(TileData tile, OmsiSplineRecord[] splines, OmsiSplineProfileCatalog profiles, string installationRoot,
            GroundData data, OmsiConnectionPoints connections = null, ISet<string> existingMaterialKeys = null)
        {
            var batches = new Dictionary<string, SplineBatch>(StringComparer.OrdinalIgnoreCase);
            foreach (var spline in splines)
            {
                data.SplineCount++;
                var profile = profiles.Get(spline.AssetPath);
                if (profile == null || profile.EditorOnly)
                    continue;
                // Wires and fences show nothing from above; the map view draws them as lines, the 3D view as strips.
                if (profile.LineKind != OmsiSplineLineKind.None)
                {
                    data.LineKinds[spline.AssetPath] = profile.LineKind;
                    data.LineSplineCount++;
                }
                var drawn = false;
                // Upright strips, such as walls of cuttings, kerb faces and fences, matter in the 3D view.
                var closeStart = spline.PreviousId == 0 && !EndOnConnection(connections, tile, spline, false);
                var closeEnd = spline.NextId == 0 && !EndOnConnection(connections, tile, spline, true);
                foreach (var surface in OmsiSplineSurface.Build(spline, profile, true, closeStart, closeEnd))
                {
                    var texture = profile.Textures[surface.TextureIndex];
                    var key = SplineTextureKey(texture);
                    if ((existingMaterialKeys == null || !existingMaterialKeys.Contains(key)) && !data.SplineTextures.ContainsKey(key))
                        data.SplineTextures[key] = ReadSplineTexture(installationRoot, texture, data.Problems);
                    if (!batches.TryGetValue(key, out var batch))
                    {
                        batch = new SplineBatch { TextureKey = key };
                        batches.Add(key, batch);
                        tile.Splines.Add(batch);
                    }

                    var first = batch.Vertices.Count;
                    for (var vertex = 0; vertex < surface.VertexCount; vertex++)
                    {
                        batch.Vertices.Add(new Vector3((float)surface.Positions[vertex * 3], (float)surface.Positions[vertex * 3 + 1],
                            (float)surface.Positions[vertex * 3 + 2]));
                        batch.Uvs.Add(new Vector2((float)surface.Uvs[vertex * 2], (float)surface.Uvs[vertex * 2 + 1]));
                    }
                    foreach (var index in surface.Triangles)
                        batch.Triangles.Add(first + index);
                    drawn = true;
                }
                if (drawn)
                    data.DrawnSplineCount++;
            }
        }

        private static bool EndOnConnection(OmsiConnectionPoints connections, TileData tile, OmsiSplineRecord spline, bool atEnd)
        {
            if (connections == null)
                return false;
            OmsiMapGeometry.GetLocalFrameAt(spline, atEnd ? spline.LengthMeters : 0.0, out var point, out _);
            return connections.Covers(tile.X, tile.Y, point.X, point.Y);
        }

        private static OmsiConnectionPoints ConnectionPointsOf(List<OmsiHolePlacement> placements,
            List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>> tiles, string installationRoot, double tileSize)
        {
            if (string.IsNullOrWhiteSpace(installationRoot))
                return null;
            return OmsiConnectionPoints.Build(placements, tiles, new OmsiJunctionCatalog(installationRoot), tileSize);
        }

        /// <summary>The connection points that spline ends of a tile may lie on, from the objects of the tile and the tiles around it.</summary>
        private OmsiConnectionPoints NearbyConnectionPoints(OmsiTileSummary tile)
        {
            if (holeSummary == null || string.IsNullOrWhiteSpace(loadedInstallationRoot))
                return null;
            refreshJunctions = refreshJunctions ?? new OmsiJunctionCatalog(loadedInstallationRoot);
            var placements = new List<OmsiHolePlacement>();
            foreach (var other in holeSummary.Tiles)
                if (Math.Abs(other.X - tile.X) <= 1 && Math.Abs(other.Y - tile.Y) <= 1)
                    foreach (var item in other.Objects)
                        placements.Add(Placement(other, item));
            var own = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>> { new KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>(tile, tile.Splines.ToArray()) };
            return OmsiConnectionPoints.Build(placements, own, refreshJunctions, tileSize);
        }

        /// <summary>Draws the terrain holes of objects and splines into masks of the tiles they reach.</summary>
        private static void AddTerrainHoles(GroundData data, List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>> tiles,
            List<OmsiHolePlacement> placements, OmsiSplineProfileCatalog profiles, string installationRoot, double tileSize, Func<OmsiSplineRecord, bool> fitted)
        {
            var available = new HashSet<long>();
            foreach (var tile in data.Tiles)
                available.Add(OmsiTerrainHoleCatalog.TileKey(tile.X, tile.Y));
            var splines = new List<KeyValuePair<long, OmsiSplineRecord>>();
            foreach (var pair in tiles)
                foreach (var spline in pair.Value)
                    splines.Add(new KeyValuePair<long, OmsiSplineRecord>(OmsiTerrainHoleCatalog.TileKey(pair.Key.X, pair.Key.Y), spline));
            var holes = new OmsiTerrainHoleCatalog(installationRoot);
            var masks = holes.Build(placements, splines, profiles, available, tileSize, fitted);
            foreach (var tile in data.Tiles)
                if (masks.TryGetValue(OmsiTerrainHoleCatalog.TileKey(tile.X, tile.Y), out var mask) && mask.HolePixelCount > 0)
                {
                    tile.Holes = mask;
                    data.HoleTileCount++;
                }
            data.Problems.AddRange(holes.Problems);
            var placementsByTile = IndexHolePlacements(holes, placements);
            var splinesByTile = IndexHoleSplines(splines, profiles);
            var tileSignatures = new Dictionary<long, string>(available.Count);
            foreach (var key in available)
                tileSignatures[key] = TileHoleSignature(key, placementsByTile, splinesByTile);
            data.Holes = new HoleSources
            {
                Catalog = holes, Profiles = profiles, Tiles = available, TileSignatures = tileSignatures
            };
        }

        private static SplineTextureData ReadSplineTexture(string installationRoot, OmsiSplineTexture texture, List<string> problems)
        {
            var result = new SplineTextureData { UsesAlpha = texture.UsesAlpha };
            try
            {
                var path = OmsiRelativePath.ResolveExistingFile(installationRoot, texture.Path);
                if (path == null)
                {
                    problems.Add(texture.Path + " not found");
                    return result;
                }
                var bytes = File.ReadAllBytes(path);
                if (OmsiImageReader.TryDecode(bytes, MaximumTextureSize, out var image))
                    result.Image = PrepareGroundImage(image);
                else
                {
                    var prepared = ObjectTexturePreparation.TryDecode(bytes, MaximumTextureSize, flipVertically: true);
                    if (prepared != null)
                        result.Prepared = prepared;
                    else
                        result.Encoded = bytes;
                }
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidDataException ||
                                              exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                problems.Add(texture.Path + ": " + exception.Message);
            }
            return result;
        }

        private static PreparedGroundImage ReadInstallationImage(string installationRoot, string relativePath, Dictionary<string, PreparedGroundImage> cache,
            List<string> problems)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                return null;
            if (cache.TryGetValue(relativePath, out var cached))
                return cached;

            OmsiImage image = null;
            try
            {
                var path = OmsiRelativePath.ResolveExistingFile(installationRoot, relativePath);
                if (path == null)
                    problems.Add(relativePath + " not found");
                else if (!OmsiImageReader.TryDecode(File.ReadAllBytes(path), MaximumTextureSize, out image))
                    problems.Add(relativePath + " has an unsupported format");
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidDataException ||
                                              exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                problems.Add(relativePath + ": " + exception.Message);
            }
            var prepared = PrepareGroundImage(image);
            cache[relativePath] = prepared;
            return prepared;
        }

        private void BeginBuild(GroundData data)
        {
            var parsedTerrain = new Dictionary<long, OmsiTerrain>();
            foreach (var tile in data.Tiles)
                if (tile.Terrain != null)
                    parsedTerrain[TileKey(tile.X, tile.Y)] = tile.Terrain;
            ParsedTerrain = parsedTerrain;
            groundRoot = new GameObject("Ground").transform;
            groundRoot.SetParent(transform, false);
            groundRoot.gameObject.SetActive(groundVisible);
            tileMesh = CreateTileMesh((float)tileSize);
            owned.Add(tileMesh);

            pendingLayer = 0;
            pendingLayerTextures.Clear();
            maskDefinitions = data.Layers.ConvertAll(layer => layer.Definition);
        }

        private bool ContinueLayerBuild(System.Diagnostics.Stopwatch watch)
        {
            while (pendingLayer < pending.Layers.Count && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
            {
                var layer = pending.Layers[pendingLayer++];
                if (shader == null)
                    continue;
                var material = new Material(shader) { renderQueue = 3000 + layer.Definition.Index };
                material.SetTexture("_MainTex", Upload(layer.Texture, pendingLayerTextures, TextureWrapMode.Repeat));
                material.SetTexture("_DetailTex", Upload(layer.Detail, pendingLayerTextures, TextureWrapMode.Repeat));
                material.SetFloat("_Repeats", (float)layer.Definition.Repeats);
                material.SetFloat("_DetailRepeats", (float)layer.Definition.DetailRepeats);
                material.SetFloat("_UseMask", layer.Definition.HasMask ? 1f : 0f);
                material.SetFloat("_DepthWrite", !layer.Definition.HasMask && threeDimensional ? 1f : 0f);
                owned.Add(material);
                layerMaterials[layer.Definition.Index] = material;
            }
            if (pendingLayer < pending.Layers.Count)
                return false;
            pendingLayerTextures.Clear();
            return true;
        }

        private List<OmsiGroundTexture> maskDefinitions = new List<OmsiGroundTexture>();

        /// <summary>
        /// Reads the masks of some tiles again after they were painted (or the painting undone): the mask files of the tile are listed anew
        /// and the layers are replaced as soon as the new masks are decoded, so painting shows while the brush moves.
        /// </summary>
        public void RefreshMasks(IEnumerable<OmsiTileSummary> tiles)
        {
            if (tiles == null || maskSource == null)
                return;
            foreach (var tile in tiles)
            {
                if (tile == null || !tileStates.TryGetValue(TileKey(tile.X, tile.Y), out var state))
                    continue;
                var paths = new List<KeyValuePair<int, string>>();
                foreach (var definition in maskDefinitions)
                    if (definition.HasMask)
                        paths.Add(new KeyValuePair<int, string>(definition.Index, definition.MaskPath(tile.FileName)));
                state.MaskVersion++;
                state.MasksLoading = true;
                pendingMaskProbes[state.Key] = new MaskProbeResult { Key = state.Key, Version = state.MaskVersion, Paths = paths };
            }
            StartMaskProbe();
        }

        private void StartMaskProbe()
        {
            if (maskProbeTask != null || pendingMaskProbes.Count == 0)
                return;
            var requests = new List<MaskProbeResult>(pendingMaskProbes.Values);
            pendingMaskProbes.Clear();
            var source = maskSource;
            maskProbeTask = Task.Run(() =>
            {
                foreach (var request in requests)
                    request.Paths.RemoveAll(pair => !source.FileExists(pair.Value));
                return requests;
            });
        }

        private void UpdateMaskProbes()
        {
            if (maskProbeTask == null || !maskProbeTask.IsCompleted)
                return;
            var task = maskProbeTask;
            maskProbeTask = null;
            if (task.IsFaulted)
            {
                Debug.LogException(task.Exception);
                // Release failed requests so a later refresh can retry rather than wait forever.
                foreach (var state in tileStates.Values)
                    if (!pendingMaskProbes.ContainsKey(state.Key))
                        state.MasksLoading = false;
            }
            else
                foreach (var request in task.Result)
                {
                    if (!tileStates.TryGetValue(request.Key, out var state) || state.MaskVersion != request.Version)
                        continue;
                    state.MaskPaths = request.Paths;
                    state.MasksLoading = false;
                    state.MasksLoaded = false;
                    if (state.MaskPaths.Count == 0)
                        RemoveMaskLayers(state);
                }
            nextMaskCheck = 0f;
            StartMaskProbe();
        }

        /// <summary>Creates the tiles a few at a time; texture uploads stop once the frame budget is spent.</summary>
        private void ContinueBuild(System.Diagnostics.Stopwatch watch)
        {
            if (!ContinueLayerBuild(watch))
                return;
            while (pendingTile < pending.Tiles.Count && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
            {
                var tile = pending.Tiles[pendingTile];
                if (!pendingTileGroundBuilt)
                {
                    BuildTileGround(tile);
                    pendingTileGroundBuilt = true;
                    pendingSplineBatch = 0;
                    if (tile.Splines.Count > 0 && watch.Elapsed.TotalMilliseconds >= UploadBudgetMilliseconds)
                        return;
                }
                if (!BuildTileSplines(tile, watch))
                    return;
                pendingTile++;
                pendingTileGroundBuilt = false;
                pendingSplineBatch = 0;
            }
            if (pendingTile < pending.Tiles.Count)
                return;

            var data = pending;
            pending = null;
            var masks = 0;
            foreach (var tile in data.Tiles)
                masks += tile.MaskPaths.Count;
            var report = "Ground textures ready: " + data.Layers.Count + " texture(s), " + masks + " tile mask(s) read as their tiles come into view, " +
                         data.DrawnSplineCount + " of " + data.SplineCount + " splines with surfaces" +
                         (data.LineSplineCount > 0 ? ", " + data.LineSplineCount + " overhead lines and fences" : string.Empty) +
                         (data.HoleTileCount > 0 ? ", terrain holes in " + data.HoleTileCount + " tile(s)" : string.Empty);
            if (data.Problems.Count > 0)
                report += "; " + data.Problems.Count + " problem(s), first: " + data.Problems[0];
            if (data.Problems.Count > 0)
                Debug.LogWarning(report + "\n" + string.Join("\n", data.Problems));
            TerrainParsed?.Invoke(new Dictionary<long, OmsiTerrain>(terrains));
            if (waterSummary != null)
                RefreshWater(waterSummary);
            Loaded?.Invoke(Loc.T("world.ground.ready", ("layers", data.Layers.Count), ("masks", masks), ("drawn", data.DrawnSplineCount), ("splines", data.SplineCount),
                ("lines", data.LineSplineCount), ("holes", data.HoleTileCount), ("problems", data.Problems.Count), ("first", data.Problems.Count > 0 ? data.Problems[0] : string.Empty)));
            RunQueuedRefreshes();
        }

        private void BuildTileGround(TileData tile)
        {
            var position = new Vector3((float)(tile.X * tileSize - originX), 0f, (float)(tile.Y * tileSize - originY));
            var mesh = tileMesh;
            if (tile.Terrain != null)
            {
                terrains[TileKey(tile.X, tile.Y)] = tile.Terrain;
                TerrainVersion++;
                mesh = CreateTerrainMesh(tile.Geometry);
                owned.Add(mesh);
            }
            var key = OmsiTerrainHoleCatalog.TileKey(tile.X, tile.Y);
            var renderers = new List<MeshRenderer>();
            // Repeated coordinates leave older geometry alive, but holes and masks still use the latest tile.
            if (tileMaterials.TryGetValue(key, out var previousRenderers) && previousRenderers.Count > 0)
                DuplicateSurfacesFor(duplicateGroundSurfaces, key).AddRange(previousRenderers);
            tileMaterials[key] = renderers;
            if (layerMaterials.TryGetValue(0, out var baseMaterial))
                renderers.Add(AddQuad("Tile " + tile.X + ", " + tile.Y, position, baseMaterial, mesh));
            tileStates[key] = new TileState { Key = key, X = tile.X, Y = tile.Y, Position = position, Mesh = mesh, MaskPaths = tile.MaskPaths };
            AddImagerySurface(tileStates[key]);
            EnsureContourSurface(tileStates[key]);
            if (tile.Holes != null)
                ApplyHoles(key, renderers, tile.Holes);
            ApplyTileVisibility(key, IsTileVisible(tile.X, tile.Y));
        }

        private bool BuildTileSplines(TileData tile, System.Diagnostics.Stopwatch watch)
        {
            if (pendingSplineBatch >= tile.Splines.Count)
                return true;
            var position = new Vector3((float)(tile.X * tileSize - originX), 0f, (float)(tile.Y * tileSize - originY));
            var key = OmsiTerrainHoleCatalog.TileKey(tile.X, tile.Y);
            var batchName = "Tile " + tile.X + ", " + tile.Y + " splines";
            while (pendingSplineBatch < tile.Splines.Count)
            {
                AddSplineBatch(batchName, position, tile.Splines[pendingSplineBatch], pending.SplineTextures, key);
                pendingSplineBatch++;
                if (pendingSplineBatch < tile.Splines.Count && watch.Elapsed.TotalMilliseconds >= UploadBudgetMilliseconds)
                {
                    ApplyTileVisibility(key, IsTileVisible(tile.X, tile.Y));
                    return false;
                }
            }
            ApplyTileVisibility(key, IsTileVisible(tile.X, tile.Y));
            return true;
        }

        private static void SetHoles(Material material, Texture2D holes)
        {
            material.SetTexture("_HoleMask", holes);
            material.SetFloat("_UseHoles", 1f);
        }

        /// <summary>The hole mask as a texture; its rows already run from the south edge, as Unity expects.</summary>
        private Texture2D UploadHoles(OmsiTerrainHoleMask mask)
        {
            var texture = new Texture2D(OmsiTerrainHoleMask.Resolution, OmsiTerrainHoleMask.Resolution, TextureFormat.R8, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "Terrain holes " + mask.TileX + ", " + mask.TileY
            };
            texture.SetPixelData(mask.Pixels, 0);
            texture.Apply(false, true);
            owned.Add(texture);
            return texture;
        }

        private void AddSplineBatch(string name, Vector3 position, SplineBatch batch, Dictionary<string, SplineTextureData> textures, long tileKey)
        {
            var material = SplineMaterial(batch.TextureKey, textures);
            if (material == null)
                return;
            var mesh = new Mesh { name = name };
            if (batch.Vertices.Count > 65000)
                mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(batch.Vertices);
            mesh.SetUVs(0, batch.Uvs);
            mesh.SetTriangles(batch.Triangles, 0);
            mesh.RecalculateBounds();
            owned.Add(mesh);

            var item = new GameObject(name) { layer = GroundLayer };
            item.transform.SetParent(groundRoot, false);
            item.transform.localPosition = position;
            item.AddComponent<MeshFilter>().sharedMesh = mesh;
            var meshRenderer = item.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            if (!tileSplineObjects.TryGetValue(tileKey, out var objects))
            {
                objects = new List<GameObject>();
                tileSplineObjects.Add(tileKey, objects);
            }
            objects.Add(item);
        }

        /// <summary>
        /// Draws the water of the map's tiles as a see-through blue surface over each tile with [water], at the heights
        /// of its corners; it shows only where the tile's ground lies below it.
        /// </summary>
        public void RefreshWater(OmsiMapSummary summary)
        {
            waterSummary = summary;
            if (summary != null && (terrainRefreshTask != null || terrainUploads.Count > 0))
                return;
            pendingWaterTiles.Clear();
            pendingWaterTile = 0;
            if (waterRoot != null)
            {
                waterRoot.gameObject.SetActive(false);
                waterRetirements.Enqueue(waterRoot.gameObject);
                waterRoot = null;
            }
            foreach (var resource in waterResources)
                waterRetirements.Enqueue(resource);
            waterResources.Clear();
            waterSurfaces.Clear();
            if (summary == null || splineShader == null)
                return;
            waterTileSize = summary.TileSizeMeters;
            foreach (var tile in summary.Tiles)
                if (tile.Water != null && tile.Water.Length >= 4 && tile.IsAvailable)
                {
                    pendingWaterTiles.Add(new WaterTile { X = tile.X, Y = tile.Y, Water = (float[])tile.Water.Clone() });
                }
        }

        private void ContinueWater(System.Diagnostics.Stopwatch watch)
        {
            while (waterRetirements.Count > 0 && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
                Destroy(waterRetirements.Dequeue());
            while (pendingWaterTile < pendingWaterTiles.Count && watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds)
                BuildWaterTile(pendingWaterTiles[pendingWaterTile++]);
            if (pendingWaterTile >= pendingWaterTiles.Count)
            {
                pendingWaterTiles.Clear();
                pendingWaterTile = 0;
            }
        }

        private void BuildWaterTile(WaterTile tile)
        {
            var size = (float)waterTileSize;
            if (waterRoot == null)
            {
                waterRoot = new GameObject("Map Water").transform;
                waterRoot.SetParent(transform, false);
            }
            // The water shows only where the ground lies below it: from above the ground writes no depth, so a mask
            // from the tile's terrain points fades it out over a metre of shore.
            const int points = OmsiTerrain.Resolution;
            var key = TileKey(tile.X, tile.Y);
            terrains.TryGetValue(key, out var terrain);
            var pixels = new Color32[points * points];
            for (var row = 0; row < points; row++)
                for (var column = 0; column < points; column++)
                {
                    var u = column / (float)(points - 1);
                    var v = row / (float)(points - 1);
                    var level = Mathf.Lerp(Mathf.Lerp(tile.Water[0], tile.Water[1], u), Mathf.Lerp(tile.Water[2], tile.Water[3], u), v);
                    var depth = terrain != null ? level - terrain[column, row] : 1f;
                    pixels[row * points + column] = new Color32(46, 97, 133, (byte)Mathf.RoundToInt(Mathf.Clamp01(depth + 0.5f) * 184f));
                }
            var mask = new Texture2D(points, points, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "Water " + tile.X + ", " + tile.Y
            };
            mask.SetPixels32(pixels);
            mask.Apply(false, true);
            var material = new Material(splineShader) { renderQueue = AlphaSplineQueue + 10, name = mask.name };
            material.SetTexture("_MainTex", mask);
            material.SetFloat("_SourceBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DestinationBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_DepthWrite", 0f);
            material.SetFloat("_UseAlpha", 1f);
            // Corners (0, 0), (edge, 0), (0, edge), (edge, edge), as tile.map.water keeps them; the UVs meet the
            // middles of the mask's edge texels, which lie on the terrain points.
            var near = 0.5f / points;
            var far = 1f - near;
            var mesh = new Mesh { name = mask.name };
            mesh.vertices = new[]
            {
                new Vector3(0f, tile.Water[0], 0f), new Vector3(size, tile.Water[1], 0f), new Vector3(0f, tile.Water[2], size), new Vector3(size, tile.Water[3], size)
            };
            mesh.uv = new[] { new Vector2(near, near), new Vector2(far, near), new Vector2(near, far), new Vector2(far, far) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            waterResources.Add(mask);
            waterResources.Add(material);
            waterResources.Add(mesh);
            var surface = new GameObject(mesh.name) { layer = GroundLayer };
            surface.transform.SetParent(waterRoot, false);
            surface.transform.localPosition = new Vector3((float)(tile.X * waterTileSize - originX), 0f, (float)(tile.Y * waterTileSize - originY));
            surface.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = surface.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (!waterSurfaces.TryGetValue(key, out var surfaces))
            {
                surfaces = new List<GameObject>();
                waterSurfaces.Add(key, surfaces);
            }
            surfaces.Add(surface);
            surface.SetActive(IsTileVisible(tile.X, tile.Y));
        }

        /// <summary>
        /// Lays a picture from the air over a tile's ground, following the terrain; null takes it away. The renderer takes
        /// the texture over and destroys it when it is replaced or cleared.
        /// </summary>
        public void SetImagery(int tileX, int tileY, Texture2D picture)
        {
            var key = TileKey(tileX, tileY);
            RemoveImagerySurface(key);
            DropSharp(key);
            imageryPlacements.Remove(key);
            if (imageryTextures.TryGetValue(key, out var old) && old != picture)
                Destroy(old);
            imageryTextures.Remove(key);
            if (picture == null)
                return;
            imageryTextures[key] = picture;
            if (tileStates.TryGetValue(key, out var state))
                AddImagerySurface(state);
        }

        /// <summary>Takes every tile's picture from the air away, as when another map opens.</summary>
        public void ClearImagery()
        {
            foreach (var key in new List<long>(imagerySurfaces.Keys))
                RemoveImagerySurface(key);
            foreach (var texture in imageryTextures.Values)
                Destroy(texture);
            imageryTextures.Clear();
            imageryPlacements.Clear();
            foreach (var key in new List<long>(sharpTextures.Keys))
                DropSharp(key);
        }

        /// <summary>
        /// Lays a tile's picture where its ground belongs under a new place of the map: a map point m goes to
        /// <c>scale · R(turn) · m + (moveX, moveY)</c>, R turning counter-clockwise. A preview of an edited placement; the picture is
        /// cut anew when it is loaded again, which takes this away.
        /// </summary>
        public void SetImageryPlacement(int tileX, int tileY, double scale, double turnDegrees, double moveX, double moveY)
        {
            var key = TileKey(tileX, tileY);
            imageryPlacements[key] = new[] { scale, turnDegrees, moveX, moveY };
            ApplyImageryPlacement(key);
        }

        /// <summary>Puts a tile's picture back on its tile.</summary>
        public void ClearImageryPlacement(int tileX, int tileY)
        {
            var key = TileKey(tileX, tileY);
            if (imageryPlacements.Remove(key))
                ApplyImageryPlacement(key);
        }

        /// <summary>How many tiles show their picture moved from the tile (see <see cref="SetImageryPlacement"/>).</summary>
        public int ImageryPlacementCount => imageryPlacements.Count;

        private void ApplyImageryPlacement(long key)
        {
            if (imagerySurfaces.TryGetValue(key, out var surface) && surface != null && tileStates.TryGetValue(key, out var state))
                PlaceImagerySurface(surface.transform, state);
        }

        private void PlaceImagerySurface(Transform surface, TileState state)
        {
            var filter = surface.GetComponent<MeshFilter>();
            if (!imageryPlacements.TryGetValue(state.Key, out var placement))
            {
                surface.localPosition = state.Position;
                surface.localRotation = Quaternion.identity;
                surface.localScale = Vector3.one;
                if (filter != null)
                    filter.sharedMesh = state.Mesh;
                DropPlacedMesh(state.Key);
                return;
            }
            // The tile's grid, moved: every point lands where the placement puts it and takes the terrain's height there, so a
            // picture moved over a slope still lies on the ground (the shared mesh would keep the heights of the old place).
            const int points = OmsiTerrain.Resolution;
            var step = tileSize / (points - 1);
            var scale = placement[0];
            var turn = placement[1] * Math.PI / 180.0;
            var cos = Math.Cos(turn);
            var sin = Math.Sin(turn);
            var vertices = new Vector3[points * points];
            var uvs = new Vector2[points * points];
            var normals = new Vector3[points * points];
            for (var row = 0; row < points; row++)
            {
                for (var column = 0; column < points; column++)
                {
                    var mapX = state.X * tileSize + column * step;
                    var mapY = state.Y * tileSize + row * step;
                    var x = scale * (mapX * cos - mapY * sin) + placement[2] - originX;
                    var y = scale * (mapX * sin + mapY * cos) + placement[3] - originY;
                    var index = row * points + column;
                    vertices[index] = new Vector3((float)x, HeightAt(new Vector2((float)x, (float)y)) + PlacedImageryLift, (float)y);
                    uvs[index] = new Vector2((float)column / (points - 1), (float)row / (points - 1));
                    normals[index] = Vector3.up;
                }
            }
            DropPlacedMesh(state.Key);
            var mesh = new Mesh { name = "Moved picture " + state.X + ", " + state.Y, vertices = vertices, normals = normals, uv = uvs, triangles = TerrainTriangles61 };
            mesh.RecalculateBounds();
            imageryPlacedMeshes[state.Key] = mesh;
            surface.localPosition = Vector3.zero;
            surface.localRotation = Quaternion.identity;
            surface.localScale = Vector3.one;
            if (filter != null)
                filter.sharedMesh = mesh;
        }

        /// <summary>How far above the terrain a moved picture lies, so it does not flicker with the ground where the two grids differ.</summary>
        private const float PlacedImageryLift = 0.08f;

        private void DropPlacedMesh(long key)
        {
            if (imageryPlacedMeshes.TryGetValue(key, out var mesh))
            {
                imageryPlacedMeshes.Remove(key);
                if (mesh != null)
                    Destroy(mesh);
            }
        }

        /// <summary>
        /// Shows a tile's full picture in place of its smaller copy, while it is near the view; null goes back to the copy.
        /// The renderer takes the texture over.
        /// </summary>
        public void SetSharpImagery(int tileX, int tileY, Texture2D picture)
        {
            var key = TileKey(tileX, tileY);
            DropSharp(key);
            if (picture == null || !imageryTextures.ContainsKey(key))
            {
                if (picture != null)
                    Destroy(picture);
                ShowImageryTexture(key);
                return;
            }
            sharpTextures[key] = picture;
            ShowImageryTexture(key);
        }

        /// <summary>Whether a tile shows its full picture now.</summary>
        public bool HasSharpImagery(int tileX, int tileY)
        {
            return sharpTextures.ContainsKey(TileKey(tileX, tileY));
        }

        /// <summary>The tiles that show their full picture now, as x and y.</summary>
        public List<KeyValuePair<int, int>> SharpTiles()
        {
            var tiles = new List<KeyValuePair<int, int>>();
            foreach (var key in sharpTextures.Keys)
                tiles.Add(new KeyValuePair<int, int>((int)(key >> 32), (int)(key & 0xffffffffL)));
            return tiles;
        }

        private void DropSharp(long key)
        {
            if (!sharpTextures.TryGetValue(key, out var sharp))
                return;
            sharpTextures.Remove(key);
            Destroy(sharp);
            ShowImageryTexture(key);
        }

        private void ShowImageryTexture(long key)
        {
            if (!imagerySurfaces.TryGetValue(key, out var surface) || surface == null)
                return;
            surface.sharedMaterial.SetTexture("_MainTex", sharpTextures.TryGetValue(key, out var sharp) ? sharp : imageryTextures.TryGetValue(key, out var picture) ? picture : null);
        }

        /// <summary>How opaque the pictures from the air lie on the ground, 0 to 1.</summary>
        public float ImageryOpacity
        {
            get => imageryOpacity;
            set
            {
                imageryOpacity = Mathf.Clamp01(value);
                foreach (var pair in imagerySurfaces)
                    ApplyTileOpacity(pair.Key, pair.Value);
            }
        }

        public bool ImageryVisible
        {
            get => imageryVisible;
            set
            {
                imageryVisible = value;
                if (imageryRoot != null)
                    imageryRoot.gameObject.SetActive(value);
            }
        }

        /// <summary>A tile's picture less opaque than the others, from 0 (hidden) to 1 (as the others).</summary>
        public void SetImageryTileOpacity(int tileX, int tileY, float factor)
        {
            var key = TileKey(tileX, tileY);
            factor = Mathf.Clamp01(factor);
            if (factor >= 1f)
                imageryTileOpacity.Remove(key);
            else
                imageryTileOpacity[key] = factor;
            if (imagerySurfaces.TryGetValue(key, out var surface))
                ApplyTileOpacity(key, surface);
        }

        /// <summary>Every tile's picture as opaque as the others again, as when another map opens.</summary>
        public void ClearImageryTileOpacity()
        {
            imageryTileOpacity.Clear();
            foreach (var pair in imagerySurfaces)
                ApplyTileOpacity(pair.Key, pair.Value);
        }

        private void ApplyTileOpacity(long key, MeshRenderer surface)
        {
            if (surface == null)
                return;
            var factor = imageryTileOpacity.TryGetValue(key, out var own) ? own : 1f;
            surface.sharedMaterial.SetFloat("_Opacity", imageryOpacity * factor);
            surface.enabled = factor > 0f;
        }

        /// <summary>How many tiles have a picture from the air.</summary>
        public int ImageryTileCount => imageryTextures.Count;

        private void AddImagerySurface(TileState state)
        {
            if (splineShader == null || state.Mesh == null || !imageryTextures.TryGetValue(state.Key, out var picture))
                return;
            if (imageryRoot == null)
            {
                imageryRoot = new GameObject("Map Imagery").transform;
                imageryRoot.SetParent(transform, false);
                imageryRoot.gameObject.SetActive(imageryVisible);
            }
            var overlay = new Material(splineShader) { renderQueue = ImageryQueue, name = "Imagery " + state.X + ", " + state.Y };
            overlay.SetTexture("_MainTex", sharpTextures.TryGetValue(state.Key, out var sharp) ? sharp : picture);
            overlay.SetFloat("_SourceBlend", (float)BlendMode.SrcAlpha);
            overlay.SetFloat("_DestinationBlend", (float)BlendMode.OneMinusSrcAlpha);
            overlay.SetFloat("_DepthWrite", 0f);
            overlay.SetFloat("_UseAlpha", 1f);
            overlay.SetFloat("_Opacity", imageryOpacity);
            var surface = new GameObject(overlay.name) { layer = GroundLayer };
            surface.transform.SetParent(imageryRoot, false);
            PlaceImagerySurface(surface.transform, state);
            surface.AddComponent<MeshFilter>().sharedMesh = state.Mesh;
            var meshRenderer = surface.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = overlay;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            if (imagerySurfaces.TryGetValue(state.Key, out var previous) && previous != null)
                DuplicateSurfacesFor(duplicateImagerySurfaces, state.Key).Add(previous);
            imagerySurfaces[state.Key] = meshRenderer;
            ApplyTileOpacity(state.Key, meshRenderer);
            surface.SetActive(IsTileVisible(state.X, state.Y));
        }

        private void RemoveImagerySurface(long key)
        {
            if (!imagerySurfaces.TryGetValue(key, out var surface))
                return;
            imagerySurfaces.Remove(key);
            DropPlacedMesh(key);
            DestroyImagerySurface(surface);
            if (duplicateImagerySurfaces.TryGetValue(key, out var duplicates))
            {
                duplicateImagerySurfaces.Remove(key);
                foreach (var duplicate in duplicates)
                    DestroyImagerySurface(duplicate);
            }
        }

        private void DestroyImagerySurface(MeshRenderer surface)
        {
            if (surface == null)
                return;
            Destroy(surface.sharedMaterial);
            Destroy(surface.gameObject);
        }

        /// <summary>One material per spline texture, shared by all tiles.</summary>
        private Material SplineMaterial(string key, Dictionary<string, SplineTextureData> textures)
        {
            if (splineMaterials.TryGetValue(key, out var material))
                return material;
            if (splineShader == null || textures == null || !textures.TryGetValue(key, out var texture))
                return null;

            material = new Material(splineShader);
            material.SetTexture("_MainTex", UploadSplineTexture(texture));
            if (texture.UsesAlpha)
            {
                material.SetFloat("_SourceBlend", (float)BlendMode.SrcAlpha);
                material.SetFloat("_DestinationBlend", (float)BlendMode.OneMinusSrcAlpha);
                material.SetFloat("_DepthWrite", 0f);
                material.SetFloat("_UseAlpha", 1f);
                material.renderQueue = AlphaSplineQueue;
            }
            else
            {
                material.renderQueue = SplineQueue;
            }
            owned.Add(material);
            splineMaterials.Add(key, material);
            return material;
        }

        private Texture2D UploadSplineTexture(SplineTextureData texture)
        {
            if (texture.Image != null)
                return Upload(texture.Image, null, TextureWrapMode.Repeat);
            if (texture.Prepared != null)
            {
                var image = texture.Prepared;
                var format = image.Comp == StbImageSharp.ColorComponents.RedGreenBlue ? TextureFormat.RGB24 : TextureFormat.RGBA32;
                var prepared = new Texture2D(image.Width, image.Height, format, true)
                {
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Trilinear,
                    anisoLevel = 4
                };
                prepared.SetPixelData(image.Data, 0);
                if (image.Width % 4 == 0 && image.Height % 4 == 0)
                {
                    prepared.Apply(true, false);
                    prepared.Compress(false);
                    prepared.Apply(false, true);
                }
                else
                {
                    prepared.Apply(true, true);
                }
                owned.Add(prepared);
                return prepared;
            }
            if (texture.Encoded == null)
                return Texture2D.grayTexture;

            var encoded = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
            if (!encoded.LoadImage(texture.Encoded, false))
            {
                Destroy(encoded);
                return Texture2D.grayTexture;
            }
            encoded.Apply(true, false);
            if (encoded.width % 4 == 0 && encoded.height % 4 == 0)
                encoded.Compress(false);
            encoded.Apply(false, true);
            owned.Add(encoded);
            return encoded;
        }

        private MeshRenderer AddQuad(string name, Vector3 position, Material material, Mesh mesh)
        {
            var quad = new GameObject(name) { layer = GroundLayer };
            quad.transform.SetParent(groundRoot, false);
            quad.transform.localPosition = position;
            quad.AddComponent<MeshFilter>().sharedMesh = mesh;
            var meshRenderer = quad.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return meshRenderer;
        }

        /// <summary>
        /// The terrain of a tile as a grid of 61 × 61 heights from the south-west corner, with the normals of its slopes;
        /// UV (0, 0) south-west, (1, 1) north-east, as for the flat tile.
        /// </summary>
        private static TerrainGeometry BuildTerrainGeometry(OmsiTerrain terrain, float size)
        {
            const int points = OmsiTerrain.Resolution;
            var step = size / (points - 1);
            var vertices = new Vector3[points * points];
            var normals = new Vector3[points * points];
            var uvs = new Vector2[points * points];
            for (var row = 0; row < points; row++)
            {
                for (var column = 0; column < points; column++)
                {
                    var index = row * points + column;
                    vertices[index] = new Vector3(column * step, terrain[column, row], row * step);
                    uvs[index] = new Vector2((float)column / (points - 1), (float)row / (points - 1));
                    // Slopes from the neighbours, one-sided at the tile edge.
                    var east = terrain[Math.Min(column + 1, points - 1), row] - terrain[Math.Max(column - 1, 0), row];
                    var north = terrain[column, Math.Min(row + 1, points - 1)] - terrain[column, Math.Max(row - 1, 0)];
                    var spanX = (Math.Min(column + 1, points - 1) - Math.Max(column - 1, 0)) * step;
                    var spanZ = (Math.Min(row + 1, points - 1) - Math.Max(row - 1, 0)) * step;
                    normals[index] = new Vector3(-east / spanX, 1f, -north / spanZ).normalized;
                }
            }
            terrain.TryGetRange(out var minimum, out var maximum);
            return new TerrainGeometry
            {
                Vertices = vertices, Normals = normals, Uvs = uvs,
                Bounds = new Bounds(new Vector3(size * 0.5f, (minimum + maximum) * 0.5f, size * 0.5f),
                    new Vector3(size, maximum - minimum, size))
            };
        }

        private static readonly int[] TerrainTriangles61 = BuildTerrainTriangles();

        private static int[] BuildTerrainTriangles()
        {
            const int points = OmsiTerrain.Resolution;
            var triangles = new int[(points - 1) * (points - 1) * 6];
            var next = 0;
            for (var row = 0; row + 1 < points; row++)
                for (var column = 0; column + 1 < points; column++)
                {
                    var corner = row * points + column;
                    triangles[next++] = corner;
                    triangles[next++] = corner + points + 1;
                    triangles[next++] = corner + 1;
                    triangles[next++] = corner;
                    triangles[next++] = corner + points;
                    triangles[next++] = corner + points + 1;
                }
            return triangles;
        }

        private static Mesh CreateTerrainMesh(TerrainGeometry geometry)
        {
            return new Mesh
            {
                name = "Terrain tile", vertices = geometry.Vertices, normals = geometry.Normals,
                uv = geometry.Uvs, triangles = TerrainTriangles61, bounds = geometry.Bounds
            };
        }

        /// <summary>A tile-sized quad from the south-west corner; UV (0, 0) south-west, (1, 1) north-east.</summary>
        private static Mesh CreateTileMesh(float size)
        {
            var mesh = new Mesh { name = "Ground tile" };
            mesh.vertices = new[] { new Vector3(0f, 0f, 0f), new Vector3(size, 0f, 0f), new Vector3(size, 0f, size), new Vector3(0f, 0f, size) };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Creates a texture with mipmaps. OMSI images run from the top row down; Unity expects the bottom row first,
        /// so the rows are reversed and the top row ends up at the north side.
        /// </summary>
        private static PreparedGroundImage PrepareGroundImage(OmsiImage image)
        {
            if (image == null)
                return null;
            int channels;
            byte[] flipped;
            if (image.Channels == 1)
            {
                channels = 1;
                var rowBytes = image.Width;
                flipped = new byte[image.Pixels.Length];
                for (var row = 0; row < image.Height; row++)
                    Buffer.BlockCopy(image.Pixels, row * rowBytes, flipped, (image.Height - 1 - row) * rowBytes, rowBytes);
            }
            else
            {
                var opaque = true;
                for (var index = 3; index < image.Pixels.Length && opaque; index += 4)
                    opaque = image.Pixels[index] == 255;

                if (opaque)
                {
                    channels = 3;
                    var width = image.Width;
                    flipped = new byte[width * image.Height * 3];
                    for (var row = 0; row < image.Height; row++)
                    {
                        var sourceRow = row * width * 4;
                        var targetRow = (image.Height - 1 - row) * width * 3;
                        for (var x = 0; x < width; x++)
                        {
                            var source = sourceRow + x * 4;
                            var target = targetRow + x * 3;
                            flipped[target] = image.Pixels[source];
                            flipped[target + 1] = image.Pixels[source + 1];
                            flipped[target + 2] = image.Pixels[source + 2];
                        }
                    }
                }
                else
                {
                    channels = 4;
                    var rowBytes = image.Width * 4;
                    flipped = new byte[image.Pixels.Length];
                    for (var row = 0; row < image.Height; row++)
                        Buffer.BlockCopy(image.Pixels, row * rowBytes, flipped, (image.Height - 1 - row) * rowBytes, rowBytes);
                }
            }
            return new PreparedGroundImage
            {
                Width = image.Width, Height = image.Height, Channels = channels,
                Compress = image.Channels == 4, Pixels = flipped
            };
        }

        private Texture2D Upload(PreparedGroundImage image, Dictionary<PreparedGroundImage, Texture2D> shared, TextureWrapMode wrap)
        {
            if (image == null)
                return Texture2D.whiteTexture;
            if (shared != null && shared.TryGetValue(image, out var existing))
                return existing;

            var format = image.Channels == 1 ? TextureFormat.R8 : image.Channels == 3 ? TextureFormat.RGB24 : TextureFormat.RGBA32;
            var texture = new Texture2D(image.Width, image.Height, format, true)
            {
                wrapMode = wrap,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            texture.SetPixelData(image.Pixels, 0);
            if (image.Compress && image.Width % 4 == 0 && image.Height % 4 == 0)
            {
                texture.Apply(true, false);
                texture.Compress(false);
                texture.Apply(false, true);
            }
            else
            {
                texture.Apply(true, true);
            }
            owned.Add(texture);
            if (shared != null)
                shared[image] = texture;
            return texture;
        }

        private void OnDestroy()
        {
            Clear();
            while (waterRetirements.Count > 0)
                Destroy(waterRetirements.Dequeue());
        }
    }
}
