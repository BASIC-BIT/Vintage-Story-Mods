using Vintagestory.API.Client;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private static readonly string[] SortValues = ["RecentlyUpdated", "Newest", "Downloads", "Follows", "Trending", "Comments", "Name"];
    private static readonly string[] SortNames = ["Recently updated", "Newest first", "Most downloads", "Most follows", "Trending", "Most comments", "Name Z to A"];
    private static readonly string[] SortAscending = ["Oldest update", "Oldest first", "Fewest downloads", "Fewest follows", "Least trending", "Fewest comments", "Name A to Z"];

    private CatalogEntry[] catalog = [];
    private CatalogTag[] catalogTags = [];
    private CatalogEntry? catalogDetail;
    private string catalogId = "";
    private string catalogSearch = "";
    private string catalogSort = SortValues[0];
    private CatalogFilter filters = new();
    private string[] catalogVersions = [];
    private readonly Dictionary<int, string> pageCursors = [];
    private bool allGameVersions;
    private bool catalogLoaded;
    private int catalogPage = 1;
    private int catalogTotal;
    private bool catalogHasMore;
    private bool catalogTruncated;
    private float catalogScroll;
    private UpdateRequest? appliedQuery;
    private UpdateRequest? requestedQuery;
    private bool splitCatalog;

    private void ClearCatalog()
    {
        catalog = [];
        catalogTags = [];
        catalogDetail = null;
        ClearCatalogPreview();
        catalogId = catalogSearch = "";
        catalogSort = SortValues[0];
        filters = new();
        editing = null;
        catalogVersions = [];
        pageCursors.Clear();
        catalogTotal = 0;
        ClearPageImages();
        allGameVersions = catalogLoaded = catalogHasMore = catalogTruncated = false;
        catalogPage = 1;
        catalogScroll = 0;
        requestedQuery = appliedQuery = null;
    }

    private void ReceiveCatalog(UpdateResponse packet)
    {
        if (packet.Action == "details")
        {
            if (packet.CatalogDetail is { } item && string.Equals(item.Id, catalogId, StringComparison.Ordinal))
            {
                catalogDetail = item;
                SelectImage(item);
                view = View.Detail;
                focusAfterCompose = splitCatalog ? "catalog:" + catalogId : "catalog-versions";
            }
            else
            {
                message = packet.Text.Length > 0 ? packet.Text : "Couldn’t load details. Select the mod again.";
                focusAfterCompose = "catalog:" + catalogId;
            }
            return;
        }

        focusAfterCompose = "catalog-search";
        if (packet.GameVersions.Length > 0) catalogVersions = packet.GameVersions;
        if (packet.CatalogTags.Length > 0) catalogTags = packet.CatalogTags;
        if (packet.CatalogPage < 1)
        {
            message = (catalogLoaded ? "Showing earlier results. " : "") +
                (packet.Text.Length > 0 ? packet.Text : "ModDB is unavailable. Search again later.");
            requestedQuery = null;
            return;
        }

        if (packet.CatalogPage == 1) pageCursors.Clear();
        if (packet.NextCursor.Length > 0) pageCursors[packet.CatalogPage + 1] = packet.NextCursor;
        else pageCursors.Remove(packet.CatalogPage + 1);
        appliedQuery = requestedQuery;
        requestedQuery = null;
        catalogLoaded = true;
        var next = packet.Catalog.DistinctBy(item => item.Id).Take(ModDb.CatalogPageSize).ToArray();
        ChangePageImages(next);
        catalog = next;
        catalogHasMore = packet.CatalogHasMore;
        catalogPage = packet.CatalogPage;
        catalogTotal = packet.CatalogTotal;
        catalogTruncated = packet.CatalogTruncated;
        catalogId = catalog.FirstOrDefault()?.Id ?? "";
        catalogDetail = null;
        ClearCatalogPreview();
        catalogScroll = 0;
        ClearVersions();
    }

    private void AddBrowse(GuiComposer composer, double top, double width, double bottom)
    {
        if (editing is not null)
        {
            AddFilters(composer, top, width, bottom);
            return;
        }
        if (galleryOpen && catalogDetail is { } gallery)
        {
            AddGallery(composer, gallery, top, width, bottom);
            return;
        }
        splitCatalog = width >= 670 && bottom - top >= 315;
        if (!splitCatalog && view == View.Detail && catalogDetail is { } selected)
        {
            AddCatalogDetail(composer, selected, 0, top, width, bottom, true);
            return;
        }
        var compact = width < 510;
        var btn = compact ? 65 : 94;
        var searchWidth = width - 2 * btn - 14;
        composer.AddTextInput(ElementBounds.Fixed(0, top, searchWidth, 31), value => catalogSearch = value,
            CairoFont.TextInput(), "catalog-search");
        var searchBox = composer.GetTextInput("catalog-search");
        searchBox.SetMaxLength(120);
        searchBox.SetPlaceHolderText(compact ? "Search mods" : "Search mods, IDs, authors or keywords");
        searchBox.SetValue(catalogSearch);
        searchBox.Enabled = !Busy;
        Button(composer, "Search", () => SearchCatalog(1), width - 2 * btn - 7, top, btn, "search", Style.Primary);
        Button(composer, "Reset", ResetCatalog, width - btn, top, btn, "catalog-reset");
        top += 39;

        var gameWidth = compact ? 101 : Math.Min(width * .30, 184);
        var version = filters.Versions.FirstOrDefault() ?? gameVersion;
        if (version == ModDb.GameFamily(gameVersion)) version += ".x";
        var game = filters.Versions.Length > 1 ? $"{filters.Versions.Length} versions"
            : compact ? version : "Game " + version;
        Button(composer, allGameVersions ? compact ? "All versions" : "All game versions" : game, ToggleGameVersion,
            0, top, gameWidth, "catalog-game", allGameVersions ? Style.Secondary : Style.SelectedTab);
        var fw = compact ? 90 : 125;
        var left = gameWidth + 7;
        var sortWidth = width - left - fw - 7;
        var available = SortValues.Where(value => value != "Follows" || !filters.UsesWebsite).ToArray();
        var names = available.Select(value => (filters.Ascending ? SortAscending : SortNames)[Array.IndexOf(SortValues, value)])
            .Select(name => FitLabel(Body(), name, sortWidth - 42)).ToArray();
        composer.AddDropDown(available, names, Array.IndexOf(available, catalogSort),
            (value, selected) =>
            {
                if (Busy || !selected || value == catalogSort) return;
                catalogSort = value;
                if (value == "Name") filters.Ascending = true;
                SearchCatalog(1);
            }, ElementBounds.Fixed(left, top, sortWidth, 30), "catalog-sort");
        var countFilters = filters.Count;
        Button(composer, countFilters == 0 ? "Filters" : $"Filters ({countFilters})", EditFilters,
            width - fw, top, fw, "catalog-filter", countFilters > 0 ? Style.SelectedTab : Style.Secondary);
        top += 41;

        if (catalog.Length == 0)
        {
            if (Busy)
            {
                var loading = requestedQuery?.SearchText.Length > 0 ? "Searching ModDB…" : "Loading mods…";
                Caption(composer, loading, Title(), 0, (top + bottom) / 2 - 12, width, EnumTextOrientation.Center);
                return;
            }
            var anotherPage = catalogLoaded && (catalogHasMore || catalogPage > 1);
            if (anotherPage)
                AddPager(composer, bottom - 31, width, $"Page {catalogPage}", catalogPage > 1, catalogHasMore, MoveCatalogPage);
            var title = !catalogLoaded ? "Find a mod" : anotherPage ? "No matches on this page" : "No matches";
            AddEmpty(composer, title, AppliedFilters(),
                catalogLoaded ? "Clear filters" : "Search ModDB", () => catalogLoaded ? ResetCatalog() : SearchCatalog(1), top, width, anotherPage ? bottom - 38 : bottom);
            return;
        }
        var w = splitCatalog ? Math.Floor(width * .43) : width;
        var term = appliedQuery?.SearchText is { Length: > 0 } query ? $" for “{query}”" : "";
        var count = catalogTotal < 0 ? $"{catalog.Length} on this page"
            : catalogTruncated ? $"First {catalogTotal} results" : catalogTotal == 1 ? "1 result" : $"{catalogTotal} results";
        var active = AppliedFilters();
        Caption(composer, count + term + (active.Length > 0 ? $"  ·  {active}" : ""), Detail(), 0, top, w);
        var listTop = top + 23;
        var rows = catalog.Select(item =>
        {
            var installedHere = installed.Any(mod => mod.Id == item.Id);
            var selectedVersion = draft.GetValueOrDefault(item.Id);
            var side = CatalogSide(item);
            var detail = string.Join("  ·  ", new[] { selectedVersion is not null ? OperatorView.SelectedVersion(selectedVersion) : installedHere ? "Installed" : "",
                side, item.Author.Length > 0 ? item.Author : item.Category == "link" ? "" : item.Id }.Where(value => value.Length > 0));
            return new Row(item.Id, item.Name, detail, selectedVersion is not null || installedHere ? Positive :
                side == "Client only" ? Warning : Muted, Thumbnail: item.Thumbnail);
        }).ToArray();
        var paging = catalogHasMore || catalogPage > 1;
        AddRows(composer, rows, splitCatalog || catalogDetail is not null ? catalogId : "",
            SelectCatalog, catalogScroll, offset => catalogScroll = offset, "catalog:", 0, listTop, w,
            Math.Max(54, bottom - listTop - (paging ? 38 : 0)));
        if (paging)
        {
            var pages = (catalogTotal + ModDb.CatalogPageSize - 1) / ModDb.CatalogPageSize;
            AddPager(composer, bottom - 31, w, pages > 0 ? $"{catalogPage} / {pages}" : $"Page {catalogPage}",
                catalogPage > 1, catalogHasMore, MoveCatalogPage);
        }
        if (splitCatalog && (catalogDetail ?? catalog.FirstOrDefault(item => item.Id == catalogId)) is { } listing)
            AddCatalogDetail(composer, listing, w + 16, top, width - w - 16, bottom, false);
    }

    private bool ResetCatalog()
    {
        catalogSearch = "";
        catalogSort = SortValues[0];
        filters = new();
        editing = null;
        allGameVersions = false;
        return SearchCatalog(1);
    }

    private UpdateRequest CatalogQuery(int page) => new()
    {
        Action = "browse",
        SearchText = catalogSearch.Trim(),
        Sort = catalogSort,
        TagIds = filters.Tags,
        Category = filters.Category,
        Side = filters.Side,
        Contributor = filters.Contributor,
        Ascending = filters.Ascending,
        GameVersions = filters.Versions,
        Cursor = pageCursors.GetValueOrDefault(page, ""),
        AllGameVersions = allGameVersions,
        HasCatalogFilters = catalogTags.Length > 0 && catalogVersions.Length > 0,
        Page = page
    };

    private bool SearchCatalog(int page)
    {
        if (Busy) return false;
        requestedQuery = CatalogQuery(page);
        return Dispatch(requestedQuery);
    }

    private bool MoveCatalogPage(int change)
    {
        if (Busy || appliedQuery is null) return false;
        return SearchCatalog(OperatorView.SameQuery(CatalogQuery(1), appliedQuery) ? catalogPage + change : 1);
    }

    private bool ToggleGameVersion()
    {
        filters.Versions = [];
        allGameVersions = !allGameVersions;
        return SearchCatalog(1);
    }

    private bool SelectCatalog(string id)
    {
        catalogId = id;
        catalogDetail = null;
        ClearCatalogPreview();
        ClearVersions();
        if (!ModDb.ValidId(id) && catalog.FirstOrDefault(item => item.Id == id) is { } resource)
        {
            catalogDetail = resource;
            SelectImage(resource);
            view = View.Detail;
            focusAfterCompose = "catalog-url";
            Redraw();
            return true;
        }
        return Request("details");
    }

    private bool BackToBrowse()
    {
        view = View.List;
        catalogDetail = null;
        ClearCatalogPreview();
        message = "";
        focusAfterCompose = "catalog:" + catalogId;
        Redraw();
        return true;
    }

    private static string CatalogSide(CatalogEntry item) => item.Category switch
    {
        "e" => "External tool",
        "o" => "Other",
        "link" => "ModDB page only",
        _ => OperatorView.Side(item.Side)
    };

    private void AddCatalogDetail(GuiComposer composer, CatalogEntry item, double x, double top, double width,
        double bottom, bool standalone)
    {
        if (standalone)
        {
            Button(composer, "Back to results", BackToBrowse, x, top, 138, "back-to-catalog");
            top += 42;
        }
        var installable = ModDb.ValidId(item.Id);
        var meta = string.Join("  ·  ", new[] { item.Author, CatalogSide(item), installable ? item.Id : "" }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        top = AddModHeader(composer, item.Name, meta, x, top, width, bottom - top - 31);
        var warning = (local, item.Side.ToLowerInvariant()) switch
        {
            (false, "client") => "Client-only mods can’t run on this server.\n\n",
            (true, "server") => "Server-only mods can’t be installed in My Mods.\n\n",
            (true, "universal" or "both") => "This mod may also need to be installed on the server.\n\n",
            _ => ""
        };
        var summary = warning + item.Summary;
        if (item.Tags.Length > 0) summary += "\n\n" + string.Join(", ", item.Tags);
        var actionY = bottom - 31;
        if (actionY - top >= 103 && (item.Downloads > 0 || item.Comments > 0 || item.Follows > 0))
        {
            Caption(composer, $"{item.Downloads:N0} downloads  ·  {item.Follows:N0} follows",
                Detail(), x, top, width);
            top += 23;
        }
        top = AddCatalogPreview(composer, item, x, top, width, actionY);
        if (actionY - top > 24)
            AddText(composer, summary, Body(), x, top, width, actionY - top - 10);

        var shortActions = width < 377;
        var first = shortActions ? 96 : 115;
        var versionsWidth = shortActions ? 101 : 113;
        var commentsWidth = Math.Min(155, width - first - (installable ? versionsWidth + 6 : 0) - 6);
        if (catalogDetail is null && item.Category != "link")
            Button(composer, "Full details", () => SelectCatalog(item.Id), x, actionY, first, "catalog-details");
        else if (SafeModDbPage(item.Url) is { } url)
            Button(composer, shortActions ? "ModDB" : "ModDB page", () =>
            {
                capi.Gui.OpenLink(url);
                return true;
            }, x, actionY, first, "catalog-url");
        if (item.Category != "link")
            Button(composer, "Comments", () => OpenComments(item.Id, item.Name), x + first + 6, actionY, commentsWidth, "comments",
                icon: Icon.Comments);
        if (installable)
            Button(composer, "All versions", () => Request("versions"), x + width - versionsWidth, actionY,
                versionsWidth, "catalog-versions", Style.Primary);
    }

    private static string? SafeModDbPage(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == "mods.vintagestory.at"
        && uri.IsDefaultPort && uri.UserInfo.Length == 0
        ? uri.AbsoluteUri : null;
}
