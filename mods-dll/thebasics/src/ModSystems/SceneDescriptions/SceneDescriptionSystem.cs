using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace thebasics.ModSystems.SceneDescriptions;

public sealed partial class SceneDescriptionSystem : ModSystem
{
    private static readonly AssetLocation SceneMarkerRecipe = new("thebasics:recipes/grid/scene-marker.json");
    private ICoreClientAPI _clientApi;
    private bool? _runtimeEnabled;
    private readonly System.Collections.Generic.HashSet<SceneDescriptionBlockEntity> _registered = new();
    private SceneMarkerIconRenderer _iconRenderer;
    private SceneMarkerSelection _selection;
    internal SceneAnalyticsObserver Analytics { get; } = new();

    internal void Register(SceneDescriptionBlockEntity marker) { _registered.Add(marker); _iconRenderer?.Register(marker); _selection?.Register(marker); }
    internal void Unregister(SceneDescriptionBlockEntity marker) { _registered.Remove(marker); _iconRenderer?.Unregister(marker); _selection?.Unregister(marker); }

    // Clients must wait for the authoritative startup state, even if chunks arrive first.
    internal static bool SceneMarkersEnabled(ICoreAPI api) => api?.ModLoader?.GetModSystem<SceneDescriptionSystem>()?._runtimeEnabled ?? (api is ICoreClientAPI ? false : api is ICoreServerAPI server
        ? BaseBasicModSystem.GetOrLoadSharedConfig(server).EnableSceneMarkers
        : ChatUiSystem.ChatUiSystem.AreSceneMarkersEnabled());

    internal void SetRuntimeEnabled(bool enabled)
    {
        if (_runtimeEnabled == enabled) return;
        _runtimeEnabled = enabled;
        foreach (var marker in _registered) marker.MarkDirty(redrawOnClient: true);
    }
    public override void Start(ICoreAPI api)
    {
        // Registered either way: an existing placed marker must not become a missing block.
        api.RegisterBlockClass("TheBasicsSceneDescriptionBlock", typeof(SceneDescriptionBlock));
        api.RegisterBlockEntityClass("TheBasicsSceneDescription", typeof(SceneDescriptionBlockEntity));
    }

    // Grid recipes are loaded in AssetsLoaded and synced to clients on connect, so dropping ours
    // here is enough to make the marker uncraftable without touching the block itself.
    public override void AssetsFinalize(ICoreAPI api)
    {
        if (api is not ICoreServerAPI server) return;
        SetRuntimeEnabled(BaseBasicModSystem.GetOrLoadSharedConfig(server).EnableSceneMarkers);
        if (_runtimeEnabled == false)
        {
            server.World.GridRecipes.RemoveAll(recipe => SceneMarkerRecipe.Equals(recipe.Name));
        }
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        Analytics.StartServer(api);
        StartNearbyServer(api);
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        _clientApi = api;
        StartNearbyClient(api);
        Analytics.StartClient(api);
        foreach (var symbol in System.Enum.GetValues<SceneMarkerSymbol>())
        {
            var shape = SceneMarkerVisuals.LoadShape(api, symbol);
            api.Gui.Icons.CustomIcons["thebasics-scene-title-" + ((int)symbol + 1)] =
                (ctx, x, y, width, height, rgba) => SceneMarkerVisuals.Draw(ctx, shape, x, y, System.Math.Min(width, height),
                    rgba is { Length: > 2 } ? (rgba[0], rgba[1], rgba[2]) : SceneMarkerVisuals.Palette(SceneMarkerColor.Parchment), symbol);
        }
        _iconRenderer = new SceneMarkerIconRenderer(api);
        _selection = new SceneMarkerSelection(api);
        api.Event.RegisterRenderer(_iconRenderer, EnumRenderStage.Opaque, "thebasics-scene-icons");
        api.Event.RegisterRenderer(_iconRenderer.OrthoPass, EnumRenderStage.Ortho, "thebasics-scene-bubbles");
    }

    public override void Dispose()
    {
        DisposeNearby();
        if (_clientApi != null)
            foreach (var symbol in System.Enum.GetValues<SceneMarkerSymbol>())
                _clientApi.Gui.Icons.CustomIcons.Remove("thebasics-scene-title-" + ((int)symbol + 1));
        if (_clientApi != null && _iconRenderer != null)
        {
            _clientApi.Event.UnregisterRenderer(_iconRenderer, EnumRenderStage.Opaque);
            _clientApi.Event.UnregisterRenderer(_iconRenderer.OrthoPass, EnumRenderStage.Ortho);
        }
        _registered.Clear();
        _runtimeEnabled = null;
        Analytics.Dispose();
        _iconRenderer?.Dispose();
        _selection?.Dispose();
        _selection = null;
        _iconRenderer = null;
        _clientApi = null;
        SceneReadMarks.ClearClientMarks();
        base.Dispose();
    }
}
