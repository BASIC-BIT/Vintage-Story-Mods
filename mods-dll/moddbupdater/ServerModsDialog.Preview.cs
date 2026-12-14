using System.Runtime.CompilerServices;
using SkiaSharp;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog
{
    private static readonly HttpClient ImageClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 1_048_576,
        Timeout = TimeSpan.FromSeconds(8)
    };

    private LoadedTexture? catalogTexture;
    private CancellationTokenSource? previewRequest;
    private bool previewUnavailable;

    private double AddCatalogPreview(GuiComposer composer, CatalogEntry item, double x, double top, double width, double height)
    {
        var uri = ApprovedImage(item.Thumbnail) ?? item.Images.Select(ApprovedImage).FirstOrDefault(candidate => candidate is not null);
        if (uri is null || height - top < 145) return top;

        if (catalogTexture is { TextureId: > 0 } texture)
        {
            var previewHeight = Math.Clamp((height - top) * .33, 42, 117);
            var scale = Math.Min((width - 20) / texture.Width, previewHeight / texture.Height);
            var bounds = ElementBounds.Fixed(x, top, texture.Width * scale, texture.Height * scale);
            composer.AddCustomRender(bounds, (_, area) =>
                capi.Render.Render2DTexture(texture.TextureId, area));
            return top + bounds.fixedHeight + 11;
        }

        if (previewRequest is not null)
            AddText(composer, "Loading ModDB image…", CairoFont.WhiteDetailText(), x, top + 7, width, 26);
        else
            Button(composer, previewUnavailable ? "Retry image preview" : "Load ModDB image", () => LoadCatalogPreview(uri),
                x, top, 174, "catalog-image");
        return top + 38;
    }

    private bool LoadCatalogPreview(Uri uri)
    {
        if (previewRequest is not null) return false;
        var source = new CancellationTokenSource();
        previewRequest = source;
        previewUnavailable = false;
        Redraw();
        _ = FetchCatalogPreview(uri, source);
        return true;
    }

    private async Task FetchCatalogPreview(Uri uri, CancellationTokenSource source)
    {
        var cancel = source.Token;
        byte[]? bytes = null;
        try
        {
            using var response = await ImageClient.GetAsync(uri, cancel).ConfigureAwait(false);
            if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType
                is "image/png" or "image/jpeg" or "image/webp")
                bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
        }

        capi.Event.EnqueueMainThreadTask(() =>
        {
            if (previewRequest != source) return;
            previewRequest = null;
            source.Dispose();
            if (bytes is not null) ApplyCatalogPreview(bytes);
            previewUnavailable = catalogTexture is null;
            if (previewUnavailable) focusAfterCompose = "catalog-image";
            Redraw();
        }, "moddbupdater-preview");
    }

    private void ApplyCatalogPreview(byte[] bytes)
    {
        try
        {
            catalogTexture = DecodeCatalogPreview(bytes);
        }
        catch (Exception error)
        {
            capi.Logger.Debug("[ModDB Updater] Could not display ModDB image: {0}", error.GetBaseException().Message);
        }
    }

    // Keep SkiaSharp resolution and native initialization inside the caller's exception handler.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private LoadedTexture DecodeCatalogPreview(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width is <= 0 or > 1024 || codec.Info.Height is <= 0 or > 1024
            || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            throw new InvalidDataException("Unsupported ModDB image format or dimensions.");

        using var image = new BitmapExternal(BitmapExternal.Decode(bytes));
        var texture = new LoadedTexture(capi);
        try
        {
            capi.Render.LoadTexture(image, ref texture, linearMag: true, clampMode: 1);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    public override void Dispose()
    {
        ClearCatalogPreview();
        base.Dispose();
    }

    private void ClearCatalogPreview()
    {
        previewRequest?.Cancel();
        previewRequest?.Dispose();
        previewRequest = null;
        catalogTexture?.Dispose();
        catalogTexture = null;
        previewUnavailable = false;
    }

    private static Uri? ApprovedImage(string value) =>
        value.Length <= 1024 && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.IdnHost is "mods.vintagestory.at" or "moddbcdn.vintagestory.at" ? uri : null;
}
