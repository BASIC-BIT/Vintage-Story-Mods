using Vintagestory.API.Client;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private sealed class CatalogFilter
    {
        public string Side = "";
        public string Category = "";
        public string Contributor = "";
        public int[] Tags = [];
        public string[] Versions = [];
        public bool Ascending;
        public bool UsesWebsite => Category is "c" or "d" or "v" or "s" || Contributor.Length > 0;
        public int Count => (Side.Length == 0 ? 0 : 1) + (Category.Length == 0 ? 0 : 1)
            + (Contributor.Length == 0 ? 0 : 1) + Tags.Length + Versions.Length;
        public CatalogFilter Copy() => (CatalogFilter)MemberwiseClone();
    }

    private enum Picker { Versions, Tags }
    private CatalogFilter? editing;
    private Picker? choosing;
    private string pickerText = "";
    private string pickerFilter = "";
    private int pickerPage;
    private float pickerScroll;
    private bool editAllVersions;

    private static readonly string[] FilterTypes = ["", "m", "c", "d", "v", "s", "e", "o"];
    private static readonly string[] FilterLabels = ["All categories", "All mods", "Code", "Content", "Theme", "Server tweaks", "External tools", "Other"];

    private string AppliedFilters()
    {
        if (appliedQuery is not { } query) return "";
        var labels = new List<string>();
        if (query.Contributor.Length > 0) labels.Add($"By {query.Contributor}");
        if (query.Side.Length > 0) labels.Add(OperatorView.Side(query.Side));
        var index = Array.IndexOf(FilterTypes, query.Category);
        if (index > 0) labels.Add(FilterLabels[index]);
        labels.AddRange(catalogTags.Where(tag => query.TagIds.Contains(tag.Id)).Select(tag => tag.Name));
        return string.Join("  ·  ", labels);
    }

    private bool EditFilters()
    {
        editing = filters.Copy();
        editAllVersions = allGameVersions;
        choosing = null;
        message = feedback = "";
        focusAfterCompose = "side-filter";
        Redraw();
        return true;
    }

    private bool BackFromFilters()
    {
        filterRevision++;
        if (choosing is { } picker)
        {
            focusAfterCompose = picker == Picker.Tags ? "tags-filter" : "versions-filter";
            choosing = null;
        }
        else
        {
            editing = null;
            focusAfterCompose = "catalog-filter";
        }
        Redraw();
        return true;
    }

    private bool ApplyFilters()
    {
        if (editing is null) return false;
        filters = editing;
        filters.Contributor = filters.Contributor.Trim();
        if (filters.UsesWebsite && catalogSort == "Follows") catalogSort = "Downloads";
        allGameVersions = editAllVersions;
        editing = null;
        choosing = null;
        return SearchCatalog(1);
    }

    private void AddFilters(GuiComposer composer, double top, double width, double bottom)
    {
        if (editing is not { } options) return;
        if (choosing is { } picker)
        {
            AddPicker(composer, picker, options, top, width, bottom);
            return;
        }
        var spacious = bottom - top >= 320;
        var w = Math.Min(width, 640);
        var x = (width - w) * .5;
        var gap = spacious ? 22 : 9;
        var col = (w - gap) * .5;
        var right = x + col + gap;
        var row = spacious ? 73 : 59;
        if (spacious)
        {
            Caption(composer, "Search filters", Title(), x, top, w);
            top += 42;
        }
        void Dropdown(string title, string key, double left, string[] values, string[] labels, string selected, Action<string> set)
        {
            Caption(composer, title, Detail(), left, top, col);
            composer.AddDropDown(values, labels.Select(label => FitLabel(Body(), label, col - 42)).ToArray(),
                Math.Max(0, Array.IndexOf(values, selected)), (value, active) =>
                {
                    if (active) set(value);
                }, ElementBounds.Fixed(left, top + 20, col, 30), key);
        }
        Dropdown("Runs on", "side-filter", x, ["", "both", "server", "client"],
            ["Any side", "Server + client", "Server only", "Client only"], options.Side, value => options.Side = value);
        Dropdown("Category or file type", "type-filter", right, FilterTypes, FilterLabels, options.Category, value => options.Category = value);
        top += row;

        Caption(composer, "Game versions", Detail(), x, top, col);
        var versionsLabel = options.Versions.Length > 0 ? string.Join(", ", options.Versions)
            : editAllVersions ? "All versions" : gameVersion;
        Button(composer, versionsLabel, () => EditPicker(Picker.Versions), x, top + 20, col, "versions-filter",
            enabled: catalogVersions.Length > 0);
        Caption(composer, "Tags", Detail(), right, top, col);
        var tags = catalogTags.Where(tag => options.Tags.Contains(tag.Id)).Select(tag => tag.Name);
        Button(composer, options.Tags.Length > 0 ? string.Join(", ", tags) : "All tags",
            () => EditPicker(Picker.Tags), right, top + 20, col, "tags-filter", enabled: catalogTags.Length > 0);
        top += row;

        Caption(composer, "Contributor", Detail(), x, top, col);
        composer.AddTextInput(ElementBounds.Fixed(x, top + 20, col, 31), value => options.Contributor = value,
            CairoFont.TextInput(), "contributor-filter");
        var author = composer.GetTextInput("contributor-filter");
        author.SetMaxLength(64);
        author.SetPlaceHolderText("ModDB name");
        author.SetValue(options.Contributor);
        Dropdown("Sort direction", "direction-filter", right, ["desc", "asc"], ["Descending", "Ascending"],
            options.Ascending ? "asc" : "desc", value => options.Ascending = value == "asc");

        var y = bottom - 31;
        var third = Math.Min(145, (w - 14) / 3);
        Button(composer, "Cancel", BackFromFilters, x, y, third, "filters-cancel");
        Button(composer, "Reset", () =>
        {
            editing = new();
            editAllVersions = false;
            Redraw();
            return true;
        }, x + third + 7, y, third, "filters-reset");
        Button(composer, "Apply", ApplyFilters, x + w - third, y, third, "filters-apply", Style.Primary, icon: Icon.Search);
    }

    private bool EditPicker(Picker picker)
    {
        choosing = picker;
        pickerFilter = pickerText = "";
        pickerPage = 0;
        pickerScroll = 0;
        focusAfterCompose = "picker-search";
        Redraw();
        return true;
    }

    private void ApplyPickerSearch(bool focusRow)
    {
        filterRevision++;
        pickerFilter = pickerText.Trim();
        pickerPage = 0;
        pickerScroll = 0;
        focusAfterCompose = "picker-search";
        if (focusRow && PickerOptions().FirstOrDefault() is { } option)
            focusAfterCompose = "picker:" + option.Id;
        else if (SingleComposer.GetTextInput("picker-search") is { } input)
            searchCaret = input.CaretPosInLine;
        Redraw();
    }

    private sealed record FilterOption(string Id, string Title);

    private FilterOption[] PickerOptions()
    {
        IEnumerable<FilterOption> values = choosing == Picker.Tags
            ? catalogTags.Select(tag => new FilterOption(tag.Id.ToString(), tag.Name))
            : catalogVersions.Select(version => new FilterOption(version, version));
        if (choosing == Picker.Versions && ModDb.GameFamily(gameVersion) is { Length: > 0 } family)
            values = values.Prepend(new FilterOption(family, $"{family}.x  ·  All patches"));
        return values.Where(item => item.Title.Contains(pickerFilter, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void AddPicker(GuiComposer composer, Picker picker, CatalogFilter options, double top, double width, double bottom)
    {
        const int size = 24;
        var tags = picker == Picker.Tags;
        var selected = tags ? options.Tags.Select(id => id.ToString()).ToHashSet()
            : options.Versions.Length > 0 ? options.Versions.ToHashSet()
            : editAllVersions ? [] : new HashSet<string> { gameVersion };
        var limit = tags ? ModDb.CatalogTagLimit : ModDb.CatalogVersionLimit;
        var items = PickerOptions();
        var pages = (items.Length + size - 1) / size;
        if (bottom - top >= 295)
        {
            Caption(composer, tags ? "Choose tags" : "Choose game versions", Title(), 0, top, width);
            top += 36;
        }
        var searchWidth = width - 112;
        composer.AddTextInput(ElementBounds.Fixed(0, top, searchWidth, 31), value =>
        {
            if (pickerText == value) return;
            pickerText = value;
            var revision = ++filterRevision;
            capi.Event.RegisterCallback(_ =>
            {
                if (revision == filterRevision && editing is not null && choosing == picker && !guide && IsOpened())
                    ApplyPickerSearch(false);
            }, 150);
        }, CairoFont.TextInput(), "picker-search");
        var search = composer.GetTextInput("picker-search");
        search.SetPlaceHolderText(tags ? "Find tags" : "Find game versions");
        search.SetMaxLength(60);
        search.SetValue(pickerText);
        Button(composer, "Clear", () =>
        {
            if (tags) options.Tags = [];
            else
            {
                options.Versions = [];
                editAllVersions = true;
            }
            Redraw();
            return true;
        }, width - 105, top, 105, "picker-clear");
        top += 41;
        var y = bottom - 31;
        var h = y - top - (pages > 1 ? 48 : 10);
        var rows = items.Skip(pickerPage * size).Take(size).Select(item => new Row(item.Id, item.Title,
            Color: selected.Contains(item.Id) ? Positive : Muted, Symbol: selected.Contains(item.Id) ? Icon.Check : Icon.Plus)).ToArray();
        if (rows.Length == 0) Caption(composer, "No matches", Body(), 0, top, width);
        else AddRows(composer, rows, "", id =>
        {
            if (!selected.Remove(id))
            {
                if (!tags)
                {
                    var family = ModDb.GameFamily(gameVersion);
                    if (id == family) selected.Clear();
                    else selected.Remove(family);
                }
                if (selected.Count < limit) selected.Add(id);
            }
            if (tags) options.Tags = selected.Select(int.Parse).Order().ToArray();
            else
            {
                options.Versions = selected.OrderDescending().ToArray();
                editAllVersions = selected.Count == 0;
                if (selected.Count == 1 && selected.Contains(gameVersion)) options.Versions = [];
            }
            focusAfterCompose = "picker:" + id;
            Redraw();
            return true;
        }, pickerScroll, value => pickerScroll = value, "picker:", 0, top, width, h);
        if (pages > 1)
            AddPager(composer, y - 38, width, $"{pickerPage + 1} / {pages}", pickerPage > 0, pickerPage + 1 < pages, change =>
            {
                pickerPage += change;
                pickerScroll = 0;
                Redraw();
                return true;
            });
        var label = selected.Count == 0 ? tags ? "All tags" : "All versions" : $"{selected.Count} of {limit} selected";
        Caption(composer, label, Detail(selected.Count == limit ? Warning : Muted), 0, y + 6, width - 118);
        Button(composer, "Done", BackFromFilters, width - 110, y, 110, "picker-done", Style.Primary);
    }
}
