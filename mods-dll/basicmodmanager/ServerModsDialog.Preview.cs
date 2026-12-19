using System.Runtime.CompilerServices;
using SkiaSharp;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private static readonly HttpClient ImageClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 5 * 1024 * 1024,
        Timeout = TimeSpan.FromSeconds(12)
    };
    private static readonly SemaphoreSlim ImageSlots = new(3);
    private sealed class Artwork : IDisposable
    {
        public readonly CancellationTokenSource Lifetime = new();
        public LoadedTexture? Texture;
        public bool Failed;

        public void Dispose()
        {
            Lifetime.Cancel();
            Lifetime.Dispose();
            Texture?.Dispose();
            Texture = null;
        }
    }

    private readonly Dictionary<string, Artwork> thumbnails = new(StringComparer.Ordinal);
    private Artwork? preview;
    private bool galleryOpen;
    private int imageIndex;

    private static void RenderImage(ICoreClientAPI api, Artwork art, double x, double y, double width, double height)
    {
        if (art.Texture is not { TextureId: > 0 } texture)
        {
            if (art.Failed) return;
            // Draw into the existing frame so a late image never moves focus or rows.
            var size = (float)Math.Min(GuiElement.scaled(4), width / 9);
            var bright = Environment.TickCount64 / 300 % 3;
            for (var i = 0; i < 3; i++)
            {
                var left = (float)(x + width * .5) + (2 * i - 2.5f) * size;
                api.Render.RenderRectangle(left, (float)(y + height * .5) - size / 2, 51, size, size,
                    i == bright ? unchecked((int)0xff9cdaff) : 0x559cdaff);
            }
            return;
        }
        var scale = Math.Min(width / texture.Width, height / texture.Height);
        var w = texture.Width * scale;
        var h = texture.Height * scale;
        api.Render.Render2DTexture(texture.TextureId, (float)(x + (width - w) * .5), (float)(y + (height - h) * .5),
            (float)w, (float)h, 51);
    }

    // Choice checks its viewport before calling GetThumbnail. Off-screen rows start no HTTP
    // work. A selected listing in the wide layout can also request its own preview.
    private Artwork? GetThumbnail(string url)
    {
        if (thumbnails.TryGetValue(url, out var cached)) return cached;
        if (ModDb.ImageUri(url) is not { } uri) return null;
        var art = new Artwork();
        thumbnails.Add(url, art);
        _ = FetchArtwork(uri, art, 160);
        return art;
    }

    private static Uri[] Images(CatalogEntry item)
    {
        var screenshots = item.Images.Take(32).Select(ModDb.ImageUri).OfType<Uri>().Distinct().ToArray();
        // The logo often repeats the first screenshot at a different resolution.
        return screenshots.Length == 0 && ModDb.ImageUri(item.Thumbnail) is { } logo ? [logo] : screenshots;
    }

    private void SelectImage(CatalogEntry item, int index = 0)
    {
        preview?.Dispose();
        preview = null;
        var images = Images(item);
        if (images.Length == 0) return;
        imageIndex = (index + images.Length) % images.Length;
        preview = new Artwork();
        _ = FetchArtwork(images[imageIndex], preview, 1536);
    }

    private bool ToggleGallery()
    {
        galleryOpen = !galleryOpen;
        focusAfterCompose = galleryOpen ? "gallery-back" : "catalog-image";
        Redraw();
        return true;
    }

    private void ImageArea(GuiComposer composer, Artwork art, double x, double y, double width, double height)
    {
        if (art.Failed && catalogDetail is { } detail)
        {
            var w = Math.Min(146, width);
            Button(composer, "Retry image", () =>
            {
                SelectImage(detail, imageIndex);
                Redraw();
                return true;
            }, x + (width - w) / 2, y + (height - 31) / 2, w, "image-retry");
            return;
        }
        // Reading the current texture at draw time avoids recomposing the dialog while typing.
        composer.AddCustomRender(ElementBounds.Fixed(x, y, width, height), (_, area) =>
        {
            RenderImage(capi, art, area.renderX, area.renderY, area.OuterWidth, area.OuterHeight);
        });
    }

    private double AddCatalogPreview(GuiComposer composer, CatalogEntry item, double x, double top, double width, double bottom)
    {
        var space = bottom - top;
        if (catalogDetail is null)
        {
            if (space < 113 || GetThumbnail(item.Thumbnail) is not { Failed: false } logo) return top;
            var h = Math.Min(96, space * .45);
            ImageArea(composer, logo, x, top, width, h);
            return top + h + 9;
        }
        var images = Images(item);
        if (images.Length == 0) return top;
        if (preview is null) SelectImage(item, imageIndex);
        var height = Math.Min(118, space * .47);
        if (space < 115)
        {
            if (space < 71) return top;
            Button(composer, $"Images ({images.Length})", ToggleGallery, x, top, 132, "catalog-image");
            return top + 38;
        }
        var controls = Math.Min(144, width * .44);
        ImageArea(composer, preview!, x, top, width - controls - 9, height);
        Button(composer, images.Length > 1 ? $"Images ({images.Length})" : "View image", ToggleGallery,
            x + width - controls, top + (height - 31) / 2, controls, "catalog-image");
        return top + height + 10;
    }

    private void AddGallery(GuiComposer composer, CatalogEntry item, double top, double width, double bottom)
    {
        var images = Images(item);
        Button(composer, "Back", ToggleGallery, 0, top, 93, "gallery-back");
        Caption(composer, item.Name, Title(), 106, top + 1, width - 106);
        top += 42;
        if (preview is null) SelectImage(item, imageIndex);
        var multiple = images.Length > 1;
        if (preview is not null)
            ImageArea(composer, preview, 0, top, width, bottom - top - (multiple ? 42 : 0));
        if (multiple)
            AddPager(composer, bottom - 31, width, $"{imageIndex + 1} / {images.Length}", true, true, change =>
            {
                SelectImage(item, imageIndex + change);
                focusAfterCompose = change < 0 ? "page-prev" : "page-next";
                Redraw();
                return true;
            });
    }

    private async Task FetchArtwork(Uri uri, Artwork art, int maxDimension)
    {
        var cancel = art.Lifetime.Token;
        BitmapExternal? image = null;
        try
        {
            await ImageSlots.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                using var response = await (artworkClient ?? ImageClient).GetAsync(uri, cancel).ConfigureAwait(false);
                if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType
                    is "image/png" or "image/jpeg" or "image/webp" or "image/gif")
                {
                    var bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
                    image = await Task.Run(() => DecodeImage(bytes, maxDimension), cancel).ConfigureAwait(false);
                }
            }
            finally
            {
                ImageSlots.Release();
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException
            or InvalidDataException or ArgumentException or TypeInitializationException or DllNotFoundException)
        {
            // A missing thumbnail must never prevent opening a listing or verifying a release.
        }

        if (cancel.IsCancellationRequested)
        {
            image?.Dispose();
            return;
        }
        capi.Event.EnqueueMainThreadTask(() =>
        {
            using var decoded = image;
            if (cancel.IsCancellationRequested) return;
            if (decoded is not null)
            {
                var texture = new LoadedTexture(capi);
                try
                {
                    capi.Render.LoadTexture(decoded, ref texture, linearMag: true, clampMode: 1);
                    art.Texture = texture;
                    return;
                }
                catch (Exception error)
                {
                    texture.Dispose();
                    capi.Logger.Debug("[BASIC Mod Manager] Could not display ModDB image: {0}", error.GetBaseException().Message);
                }
            }
            art.Failed = true;
            if (art == preview && section == Section.Browse && editing is null && !Busy
                && SingleComposer?.CurrentTabIndexElement is not GuiElementTextInput) Redraw();
        }, "basicmodmanager-artwork");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static BitmapExternal DecodeImage(byte[] bytes, int limit)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width is <= 0 or > 4096 || codec.Info.Height is <= 0 or > 4096
            || (long)codec.Info.Width * codec.Info.Height > 9_000_000
            || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp
                or SKEncodedImageFormat.Gif))
            throw new InvalidDataException("Unsupported ModDB image format or dimensions.");
        var scale = (double)limit / Math.Max(codec.Info.Width, codec.Info.Height);
        if (scale >= 1) return new BitmapExternal(BitmapExternal.Decode(bytes));
        using var original = BitmapExternal.Decode(bytes);
        var size = new SKSizeI(Math.Max(1, (int)(original.Width * scale)), Math.Max(1, (int)(original.Height * scale)));
        var scaled = original.Resize(size, new SKSamplingOptions(SKFilterMode.Linear))
            ?? throw new InvalidDataException("Couldn’t scale the ModDB image.");
        return new BitmapExternal(scaled);
    }

    public override void Dispose()
    {
        ClearCatalogPreview();
        ClearPageImages();
        base.Dispose();
    }

    // Keep at most one previous page of finished 160 px thumbnails for Back. Cancel
    // unfinished off-screen work and let failed images retry when they reappear.
    private void ChangePageImages(CatalogEntry[] next)
    {
        var visible = next.Take(ModDb.CatalogPageSize).Select(item => item.Thumbnail).ToHashSet(StringComparer.Ordinal);
        var previous = catalog.Take(ModDb.CatalogPageSize).Select(item => item.Thumbnail).ToHashSet(StringComparer.Ordinal);
        foreach (var (url, image) in thumbnails.ToArray())
        {
            if (visible.Contains(url) && !image.Failed || previous.Contains(url) && image.Texture is not null) continue;
            thumbnails.Remove(url);
            image.Dispose();
        }
    }

    private void ClearPageImages()
    {
        foreach (var image in thumbnails.Values) image.Dispose();
        thumbnails.Clear();
    }

    private void ClearCatalogPreview()
    {
        preview?.Dispose();
        preview = null;
        galleryOpen = false;
        imageIndex = 0;
    }
}
