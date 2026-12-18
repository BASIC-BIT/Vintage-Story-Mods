using System.Globalization;
using System.Text.Json;
using Cairo;
using Vintagestory.API.Client;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private string commentId = "";
    private string commentTitle = "";
    private bool ShowingComments => commentId.Length > 0;
    private readonly DiscussionCache discussions = new();
    private Discussion? discussion;
    private CancellationTokenSource? commentLoad;
    private Range[] commentPages = [];
    private int commentPage;
    private float commentScroll;
    private bool commentFailure;

    private bool OpenComments(string id, string title)
    {
        if (Busy || ShowingComments || id.Length == 0) return false;
        filterRevision++;
        commentId = id;
        commentTitle = title;
        if (discussions.Get(id) is { } cached)
        {
            ShowDiscussion(cached);
            Redraw();
            return true;
        }
        focusAfterCompose = "comments-back";
        return LoadComments();
    }

    private void ShowDiscussion(Discussion value)
    {
        discussion = value;
        commentPages = value.Pages();
        commentPage = 0;
        commentScroll = 0;
        if (!guide) focusAfterCompose = "comments-scroll";
    }

    // The explicit Refresh button always reaches ModDB, even when the cache is fresh.
    private bool LoadComments()
    {
        if (!ShowingComments || commentLoad is not null) return false;
        commentFailure = false;
        commentLoad = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        Redraw();
        _ = FetchComments(commentId, commentLoad);
        return true;
    }

    // Public, read-only data. Fetch it on demand on the operator's client like catalog artwork.
    // A large discussion never travels in a game packet or blocks a server operation.
    private async Task FetchComments(string id, CancellationTokenSource request)
    {
        var token = request.Token;
        Discussion? loaded = null;
        try
        {
            if (readDiscussion is not null) loaded = await readDiscussion(id, token).ConfigureAwait(false);
            else
            {
                using var db = new ModDb();
                loaded = await db.Comments(id, token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException
            or ArgumentException or InvalidDataException)
        {
            // Keep an earlier successful read in place on refresh failure.
        }
        if (!ReferenceEquals(request, Volatile.Read(ref commentLoad))) return;
        capi.Event.EnqueueMainThreadTask(() =>
        {
            if (!ReferenceEquals(request, commentLoad)) return;
            request.Dispose();
            commentLoad = null;
            if (!IsOpened()) return;
            commentFailure = loaded is null;
            if (loaded is not null)
            {
                discussions.Store(id, loaded);
                ShowDiscussion(loaded);
            }
            else if (!guide) focusAfterCompose = "comments-refresh";
            Redraw();
        }, "basicmodmanager-comments");
    }

    private void CloseComments()
    {
        var request = commentLoad;
        commentLoad = null;
        request?.Cancel();
        request?.Dispose();
        discussion = null;
        commentId = commentTitle = "";
        commentPages = [];
        commentFailure = false;
        commentPage = 0;
        commentScroll = 0;
    }

    private bool BackFromComments()
    {
        CloseComments();
        focusAfterCompose = "comments";
        Redraw();
        return true;
    }

    private bool MoveCommentPage(int delta)
    {
        var next = commentPage + delta;
        if (next < 0 || next >= commentPages.Length) return false;
        commentPage = next;
        commentScroll = 0;
        focusAfterCompose = delta > 0 && next + 1 < commentPages.Length ? "page-next"
            : delta < 0 && next > 0 ? "page-prev" : "comments-scroll";
        Redraw();
        return true;
    }

    private void AddComments(GuiComposer composer, double top, double width, double bottom)
    {
        var loading = commentLoad is not null;
        var count = discussion?.Comments.Length ?? 0;
        var subtitle = loading ? "Loading comments…" : commentFailure ? "Couldn’t refresh ModDB"
            : count == 1 ? "1 comment" : $"{count:N0} comments";
        var url = width >= 525 && discussion is not null ? SafeModDbPage(discussion.PageUrl) : null;
        var titleWidth = width - (url is null ? 186 : 307);
        RaisedPanel(composer, 0, top, width, 54);
        Button(composer, "Back", BackFromComments, 9, top + 11, 60, "comments-back");
        Caption(composer, commentTitle, Body(Accent), 81, top + 7, titleWidth);
        Caption(composer, subtitle, Detail(commentFailure ? Warning : Muted), 81, top + 28, titleWidth);
        if (url is not null)
            Button(composer, "ModDB page", () =>
            {
                capi.Gui.OpenLink(url + "#comments");
                return true;
            }, width - 215, top + 11, 115, "comments-url");
        Button(composer, commentFailure ? "Retry" : "Refresh", LoadComments,
            width - 93, top + 11, 84, "comments-refresh", enabled: !loading);
        top += 64;
        if (discussion is null || count == 0)
        {
            if (focusAfterCompose == "comments-scroll") focusAfterCompose = "comments-back";
            var text = loading ? "Reading the discussion on ModDB…" : commentFailure
                ? "Couldn’t load these comments. Try again in a moment." : "No comments yet.";
            AddText(composer, text, Body(commentFailure ? Warning : White), 10, top + 12, width - 20, bottom - top - 12);
            return;
        }

        if (discussion.Incomplete || commentFailure)
        {
            Caption(composer, commentFailure ? "Showing the last discussion loaded."
                : "Some names or reply links are unavailable.", Detail(Warning), 0, top, width);
            top += 23;
        }
        var pages = commentPages.Length;
        if (pages > 1)
        {
            AddPager(composer, bottom - 31, width, $"{commentPage + 1} / {pages}", commentPage > 0,
                commentPage + 1 < pages, MoveCommentPage);
            bottom -= 40;
        }

        // Keep a single viewport-sized texture even for long discussions or high GUI scales.
        var clip = ElementBounds.Fixed(9, top + 6, width - 36, bottom - top - 12);
        var feed = new CommentFeed(capi, clip, discussion.Comments[commentPages[commentPage]]);
        composer.AddInset(ElementBounds.Fixed(0, top, width, bottom - top), 2)
            .AddInteractiveElement(feed, "comments-feed");
        if (feed.ContentHeight <= clip.fixedHeight)
        {
            if (focusAfterCompose == "comments-scroll") focusAfterCompose = "comments-back";
            return;
        }
        var bar = new PanelScrollbar(capi, offset => commentScroll = feed.Offset = offset,
            ElementBounds.Fixed(width - 20, top + 6, 13, clip.fixedHeight), clip);
        composer.AddInteractiveElement(bar, "comments-scroll");
        afterCompose.Add(() =>
        {
            var saved = commentScroll;
            bar.SetHeights((float)clip.fixedHeight, feed.ContentHeight);
            bar.CurrentYPosition = Math.Clamp(saved, 0, feed.ContentHeight - (float)clip.fixedHeight);
            bar.TriggerChanged();
        });
    }

    private sealed class CommentFeed : GuiElementControl
    {
        private sealed record Block(double Top, double Bottom, double Left, string Name, string Date,
            string Reference, bool ByAuthor, string[] Lines);

        private readonly List<Block> blocks = [];
        private readonly TextDrawUtil draw = new();
        private readonly CairoFont body = Body();
        private readonly CairoFont date = Detail();
        private readonly CairoFont author = Body(Accent).WithWeight(FontWeight.Bold);
        private readonly CairoFont owner = Body(Positive).WithWeight(FontWeight.Bold);
        private LoadedTexture texture;
        private float renderedOffset = -1;
        internal float Offset { get; set; }
        internal float ContentHeight { get; }
        public override bool Focusable => false;

        internal CommentFeed(Vintagestory.API.Client.ICoreClientAPI api, ElementBounds bounds, ModComment[] entries)
            : base(api, bounds)
        {
            texture = new LoadedTexture(api);
            var layout = new CommentLayout(text => body.GetTextExtents(text).XAdvance);
            var y = 0d;
            foreach (var entry in entries)
            {
                var left = 6 + Math.Min(entry.Depth, 4) * (bounds.fixedWidth < 390 ? 11 : 20);
                var width = bounds.fixedWidth - left - 7;
                var lines = layout.Wrap(entry.Body, scaled(width - 2));
                var name = entry.IsModAuthor ? entry.Author + "  ·  Author" : entry.Author;
                var link = entry.HiddenParent ? "Reply to a hidden comment"
                    : entry.ParentId > 0 ? $"Reply to {entry.ReplyTo}" : "";
                var end = y + 32 + (link.Length > 0 ? 19 : 0) + lines.Length * 20 + 10;
                blocks.Add(new(y, end, left, FitLabel(entry.IsModAuthor ? owner : author, name, width - 100),
                    entry.Date, FitLabel(date, link, width), entry.IsModAuthor, lines));
                y = end;
            }
            ContentHeight = (float)y;
        }

        public override void ComposeElements(Context ctx, ImageSurface surface)
        {
            Bounds.CalcWorldBounds();
            renderedOffset = -1;
        }

        public override void RenderInteractiveElements(float deltaTime)
        {
            if (renderedOffset != Offset) RenderFeed();
            api.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, Bounds);
        }

        private void RenderFeed()
        {
            var width = (int)Bounds.OuterWidth;
            var height = (int)Bounds.OuterHeight;
            using var canvas = new ImageSurface(Format.Argb32, width, height);
            using var ctx = genContext(canvas);
            void Text(string text, CairoFont font, double left, double top)
            {
                if (text.Length == 0 || top < -23 || top >= Bounds.fixedHeight) return;
                font.SetupContext(ctx);
                draw.DrawTextLine(ctx, font, text, scaled(left), scaled(top));
            }
            foreach (var block in blocks)
            {
                if (block.Bottom <= Offset || block.Top >= Offset + Bounds.fixedHeight) continue;
                var y = block.Top - Offset;
                if (block.Left > 6)
                {
                    ctx.SetSourceRGBA(.96, .78, .48, .6);
                    ctx.Rectangle(scaled(block.Left - 8), scaled(y + 5), scaled(2), scaled(block.Bottom - block.Top - 10));
                    ctx.Fill();
                }
                else if (block.Top > 0)
                {
                    ctx.SetSourceRGBA(.94, .82, .63, .25);
                    ctx.Rectangle(0, scaled(y), width, scaled(1));
                    ctx.Fill();
                }
                Text(block.Name, block.ByAuthor ? owner : author, block.Left, y + 7);
                Text(block.Date, date, Bounds.fixedWidth - 7 - date.GetTextExtents(block.Date).XAdvance / scaled(1), y + 8);
                y += 29;
                if (block.Reference.Length > 0)
                {
                    Text(block.Reference, date, block.Left, y);
                    y += 19;
                }
                var start = Math.Max(0, (int)Math.Floor(-y / 20));
                for (var line = start; line < block.Lines.Length && y + line * 20 < Bounds.fixedHeight; line++)
                    Text(block.Lines[line], body, block.Left, y + line * 20);
            }
            generateTexture(canvas, ref texture);
            renderedOffset = Offset;
        }

        public override void Dispose()
        {
            texture.Dispose();
            base.Dispose();
        }
    }
}

// A large log in a single post can contain thousands of words. Measure each distinct text
// element once per page in the current font and scale. Keep emoji and combining marks together.
internal sealed class CommentLayout(Func<string, double> measure)
{
    private readonly Dictionary<string, double> advances = new(StringComparer.Ordinal);

    internal string[] Wrap(string body, double width)
    {
        var lines = new List<string>();
        foreach (var paragraph in body.ReplaceLineEndings("\n").Split('\n'))
        {
            var start = 0;
            var space = -1;
            var used = 0d;
            for (var pos = 0; pos < paragraph.Length;)
            {
                var element = StringInfo.GetNextTextElement(paragraph, pos);
                if (!advances.TryGetValue(element, out var advance))
                    advances[element] = advance = measure(element);
                if (element == " ") space = pos;
                if (pos > start && used + advance > width)
                {
                    lines.Add(paragraph[start..(space > start ? space : pos)]);
                    start = pos = space > start ? space + 1 : pos;
                    space = -1;
                    used = 0;
                    continue;
                }
                used += advance;
                pos += element.Length;
            }
            if (start < paragraph.Length || paragraph.Length == 0) lines.Add(paragraph[start..]);
        }
        return lines.ToArray();
    }
}
