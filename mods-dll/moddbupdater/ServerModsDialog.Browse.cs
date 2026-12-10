using Vintagestory.API.Client;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog
{
    private static readonly string[] SortValues = ["RecentlyUpdated", "Newest", "Downloads", "Follows", "Trending", "Comments"];
    private static readonly string[] SortNames = ["Recently updated", "Newest first", "Most downloads", "Most follows", "Trending", "Most comments"];

    private CatalogEntry[] catalog = [];
    private CatalogTag[] catalogTags = [];
    private CatalogEntry? catalogDetail;
    private string catalogId = "";
    private string catalogSearch = "";
    private string catalogSort = SortValues[0];
    private int catalogTag;
    private bool allGameVersions;
    private bool catalogLoaded;
    private int catalogPage = 1;
    private int catalogTotal;
    private bool catalogHasMore;
    private bool catalogTruncated;
    private float catalogScroll;
    private UpdateRequest? lastCatalogQuery;

    private void ClearCatalog()
    {
        catalog = [];
        catalogTags = [];
        catalogDetail = null;
        ClearCatalogPreview();
        catalogId = catalogSearch = "";
        catalogSort = SortValues[0];
        catalogTag = catalogTotal = 0;
        allGameVersions = catalogLoaded = catalogHasMore = catalogTruncated = false;
        catalogPage = 1;
        catalogScroll = 0;
        lastCatalogQuery = null;
    }

    private void ReceiveCatalog(UpdateResponse packet)
    {
        if (packet.Action == "details")
        {
            if (packet.CatalogDetail is { } item && string.Equals(item.Id, catalogId, StringComparison.Ordinal))
            {
                catalogDetail = item;
                view = View.Detail;
                focusAfterCompose = "catalog-versions";
            }
            else
            {
                message = packet.Text.Length > 0 ? packet.Text : "Mod details are unavailable. Try again.";
                focusAfterCompose = "catalog-" + catalogId;
            }
            return;
        }

        focusAfterCompose = "catalog-search";
        if (packet.CatalogTags.Length > 0) catalogTags = packet.CatalogTags;
        if (packet.CatalogPage < 1)
        {
            message = packet.Text.Length > 0 ? packet.Text : "ModDB is unavailable. Try searching again.";
            return;
        }

        catalogLoaded = true;
        catalog = packet.Catalog.DistinctBy(item => item.Id).ToArray();
        catalogHasMore = packet.CatalogHasMore;
        catalogPage = packet.CatalogPage;
        catalogTotal = packet.CatalogTotal;
        catalogTruncated = packet.CatalogTruncated;
        catalogId = "";
        catalogDetail = null;
        ClearCatalogPreview();
        catalogScroll = 0;
        ClearVersions();
    }

    private Action? AddBrowse(GuiComposer composer, double top, double width, double height)
    {
        if (view == View.Detail && catalogDetail is { } detail)
        {
            AddCatalogDetail(composer, detail, top, width, height);
            return null;
        }

        composer.AddTextInput(ElementBounds.Fixed(0, top, width - 102, 29), value => catalogSearch = value,
            CairoFont.TextInput(), "catalog-search");
        var searchBox = composer.GetTextInput("catalog-search");
        searchBox.SetMaxLength(120);
        searchBox.SetValue(catalogSearch);
        Button(composer, "Search", () => SearchCatalog(1), width - 94, top, 94, "search");
        top += 39;

        var dropdownWidth = Math.Min(208, (width - 12) * .5);
        var gameLabel = allGameVersions ? "All game versions" : "This game version";
        Button(composer, gameLabel, ToggleGameVersion, 0, top, 146, "catalog-game");
        top = AddText(composer, "Sort and filter by tag", CairoFont.WhiteDetailText().WithColor(Muted),
            158, top + 7, width - 158, 23) + 14;
        var tagValues = new[] { "0" }.Concat(catalogTags.Select(tag => tag.Id.ToString())).ToArray();
        var tagLabels = new[] { "All tags" }.Concat(catalogTags.Select(tag => FitLabel(CairoFont.WhiteDetailText(), tag.Name, dropdownWidth - 20))).ToArray();
        composer.AddDropDown(SortValues, SortNames, Array.IndexOf(SortValues, catalogSort),
            (value, selected) => { if (!Busy && selected) catalogSort = value; },
            ElementBounds.Fixed(0, top, dropdownWidth, 29), "catalog-sort")
            .AddDropDown(tagValues, tagLabels, Math.Max(0, Array.IndexOf(tagValues, catalogTag.ToString())),
                (value, selected) => { if (!Busy && selected && int.TryParse(value, out int id)) catalogTag = id; },
                ElementBounds.Fixed(dropdownWidth + 8, top, dropdownWidth, 29), "catalog-tag");
        top += 39;

        if (catalog.Length == 0)
        {
            var empty = catalogLoaded ? "No mods matched this search."
                : Busy ? "" : "Choose Search to load ModDB.";
            AddText(composer, empty, CairoFont.WhiteSmallText(), 0, top, width, 54);
            return null;
        }

        if (catalogTruncated)
            top = AddText(composer, "Refine your search to see results beyond ModDB’s limit.",
                CairoFont.WhiteDetailText().WithColor(Muted), 0, top, width, 38) + 5;

        var listHeight = Math.Clamp(height - top - 50, 65, Math.Min(360, Math.Max(65, catalog.Length * 35 + 12)));
        var restore = AddRows(composer, catalog.Select(entry => new Row(entry.Id, entry.Name)).ToArray(), catalogId,
            SelectCatalog, catalogScroll, offset => catalogScroll = offset, "catalog-", top, width, listHeight);
        top += listHeight + 8;
        var label = catalogTotal > 0 ? $"Page {catalogPage}  ·  {catalogTotal} matches" : $"Page {catalogPage}";
        AddPager(composer, top, width, label, catalogPage > 1, catalogHasMore, MoveCatalogPage);
        return restore;
    }

    private bool ToggleGameVersion()
    {
        allGameVersions = !allGameVersions;
        return SearchCatalog(1);
    }

    private bool SearchCatalog(int page)
    {
        if (Busy) return false;
        var request = new UpdateRequest
        {
            Action = "browse", SearchText = catalogSearch.Trim(), Sort = catalogSort, TagId = catalogTag,
            AllGameVersions = allGameVersions, Page = page
        };
        if (!send(request)) return false;
        lastCatalogQuery = request;
        return true;
    }

    private bool MoveCatalogPage(int change)
    {
        if (Busy || lastCatalogQuery is null) return false;
        return send(new UpdateRequest
        {
            Action = "browse", SearchText = lastCatalogQuery.SearchText, Sort = lastCatalogQuery.Sort,
            TagId = lastCatalogQuery.TagId, AllGameVersions = lastCatalogQuery.AllGameVersions, Page = catalogPage + change
        });
    }

    private bool SelectCatalog(string id)
    {
        catalogId = id;
        catalogDetail = null;
        ClearCatalogPreview();
        ClearVersions();
        return Request("details");
    }

    private bool BackToBrowse()
    {
        view = View.List;
        message = "";
        focusAfterCompose = "catalog-" + catalogId;
        Redraw();
        return true;
    }

    private void AddCatalogDetail(GuiComposer composer, CatalogEntry item, double top, double width, double height)
    {
        Button(composer, "Back to results", BackToBrowse, 0, top, 125, "back-to-catalog");
        if (SafeModDbPage(item.Url) is { } url)
            Button(composer, "Open ModDB page", () =>
            {
                capi.Gui.OpenLink(url);
                return true;
            }, width - 143, top, 143, "catalog-url");
        top += 41;
        top = AddCatalogPreview(composer, item, top, width, height);
        var context = string.Join(" · ", new[] { item.Author, item.Side }.Where(value => !string.IsNullOrWhiteSpace(value)));
        top = AddPresentation(composer, new UpdatePresentation
        {
            Heading = item.Name, Context = context, Summary = item.Summary,
            DetailsLabel = "Tags", Details = string.Join(", ", item.Tags)
        }, top, width, height - 45);
        Button(composer, "All versions", () => Request("versions"), 0, top, 125, "catalog-versions");
    }

    private static string? SafeModDbPage(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == "mods.vintagestory.at"
        && uri.IsDefaultPort && uri.UserInfo.Length == 0
        ? uri.AbsoluteUri : null;
}
