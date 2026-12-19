using BasicModManager;
using TheBasics.GuiPreview;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

// Render the shipping dialogs against deterministic local replies. No credentials, network or game
// process are involved. Run from the root with VINTAGE_STORY set to a full game installation.
var game = Environment.GetEnvironmentVariable("VINTAGE_STORY") ?? throw new InvalidOperationException("Set VINTAGE_STORY.");
var output = Path.GetFullPath(args.FirstOrDefault() ?? ".tmp/basicmodmanager-preview");
var size = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 500;
if (size is < 8 or > 2000) throw new ArgumentOutOfRangeException(nameof(size), "Use 8 to 2000 rows.");
Directory.CreateDirectory(output);
foreach (var local in new[] { false, true })
foreach (var (mode, width, height, scale) in new[] { ("wide", 1080, 700, 1d), ("compact", 810, 900, 1.5d) })
{
    using var host = new PreviewHost(game, "mods-dll/thebasics/assets", width, height, scale);
    var api = host.Api;
    var queue = new Queue<UpdateRequest>();
    var searches = new Queue<UpdateRequest>();
    var switches = new Queue<UpdateRequest>();
    var commentRequest = new TaskCompletionSource<Discussion>();
    var fixture = new Discussion([
        new(101, "Hazel", "Oct 14, 2026", "Does the orchard journal keep its entries when I update an existing world?"),
        new(102, "Rowan", "Oct 15, 2026", "Yes, your entries carry over. Open the journal once to refresh the calendar.",
            101, "Hazel", 1, true),
        new(103, "Hazel", "Oct 16, 2026", "That worked. My pear trees still have their first harvest dates.", 102, "Rowan", 2),
        new(104, "Moss", "Oct 16, 2026", "Can I share a journal with another player?", 101, "Hazel", 1),
        new(105, "Alder", "Oct 11, 2026", "The calendar is useful on a long season server."),
        .. Enumerable.Range(106, 22).Select(i => new ModComment(i, "Cedar", "Oct 9, 2026", "Field note " + i))
    ], "");
    using var artwork = new HttpClient(new DelayedArtwork());
    using var dialog = new ServerModsDialog(api, request =>
    {
        if (request.Action == "browse")
        {
            searches.Enqueue(request);
            return true;
        }
        if (request.Action is "disable" or "enable")
        {
            switches.Enqueue(request);
            return true;
        }
        if (request.Action != "metadata") throw new InvalidOperationException("Unexpected preview action " + request.Action);
        queue.Enqueue(request);
        return true;
    }, (_, _) => commentRequest.Task, local, artwork);
    var compact = mode == "compact";
    void Save(string name)
    {
        var path = Path.Combine(output, (local ? "local-" : "") + mode + "-" + name + ".png");
        host.Canvas.SavePng(path);
        Console.WriteLine(path);
    }
    void Frame(string name)
    {
        host.FlushMainThreadTasks();
        host.SetMouse(-1, -1);
        host.RenderGuiDialog(dialog);
        Save(name);
    }
    void Click(string key)
    {
        var bounds = dialog.SingleComposer.GetElement(key)?.Bounds ?? throw new InvalidOperationException("Missing " + key);
        var x = (int)(bounds.renderX + bounds.OuterWidth / 2);
        var y = (int)(bounds.renderY + bounds.OuterHeight / 2);
        host.SetMouse(x, y);
        dialog.OnMouseDown(new MouseEvent(x, y, EnumMouseButton.Left, 0));
        dialog.OnMouseUp(new MouseEvent(x, y, EnumMouseButton.Left, 0));
        host.FlushMainThreadTasks();
    }

    // Only the neighbouring game buttons are fixtures. The BASIC Mod Manager panel and placement are production code.
    using (var menu = api.Gui.CreateCompo("escape-fixture", ElementStdBounds.AutosizedMainDialog)
        .AddShadedDialogBG(ElementStdBounds.DialogBackground().WithFixedPadding(GuiStyle.ElementToDialogPadding), false)
        .BeginChildElements()
        .AddStaticText("Game is still running", CairoFont.WhiteSmallishText().WithFontSize(25),
            EnumTextOrientation.Center, ElementStdBounds.MenuButton(0).WithFixedWidth(330))
        .AddButton("Back to Game", () => false, ElementStdBounds.MenuButton(1).WithFixedWidth(330))
        .AddButton("Settings", () => false, ElementStdBounds.MenuButton(1.5f).WithFixedWidth(330))
        .AddButton("Command Handbook", () => false, ElementStdBounds.MenuButton(2.5f).WithFixedWidth(330),
            CairoFont.ButtonText().WithFontSize(18))
        .AddButton("Disconnect", () => false, ElementStdBounds.MenuButton(3.5f).WithFixedWidth(330))
        .EndChildElements().Compose(false))
    {
        var b = menu.Bounds;
        var layout = PausePanel.Place(width / scale, height / scale, b.renderX / scale, b.renderY / scale,
            b.OuterWidth / scale, b.OuterHeight / scale, both: !local) ?? throw new InvalidOperationException("Pause panel unavailable.");
        using var panel = PauseMenu.ComposePanel(api, layout, local ? null : () => true, () => true);
        if (panel.GetElement("basicmodmanager-localmods") is null ||
            (panel.GetElement("basicmodmanager-servermods") is not null) == local)
            throw new InvalidOperationException("Wrong controls for this permission.");
        host.Canvas.Clear(41, 48, 40, 255);
        menu.Render(.016f);
        panel.Render(.016f);
        menu.PostRender(.016f);
        panel.PostRender(.016f);
        Save("pause");
    }

    var rows = Enumerable.Range(0, size).Select(index => new InstalledModEntry
    {
        Name = index switch
        {
            0 => "Orchard Almanac", 1 => "Pit Kiln Shelves", 2 => "Rain Collectors", 3 => "Rope Bridges",
            _ => $"Sample mod {index + 1:D3}"
        },
        Id = "example" + index, Version = "1.2.0", Status = "Unchecked", DetailsPending = true
    }).ToArray();
    var initial = new UpdateResponse { Action = "installed", Allowed = true, GameVersion = "1.22.7",
        InstalledMods = rows, Presentation = new UpdatePresentation { Heading = "Dependencies satisfied" } };
    dialog.ShowOpening("installed");
    Frame("opening");
    dialog.Receive(initial);
    Frame("loading");
    if (compact) Click("installed:example0");
    dialog.PollMetadata(100);
    var pending = queue.Dequeue();
    var first = rows.Take(4).Select((row, i) => Loaded(row, i, local)).ToArray();
    dialog.ReceiveMetadata(new UpdateResponse { Action = "metadata", Allowed = true,
        Sequence = pending.Sequence, InstalledMods = first });
    dialog.PollMetadata(500);
    Frame("partial");
    if (compact) Click("installed-back");
    Click("updates-filter");
    if (dialog.SingleComposer.GetElement("update-all") is not null) throw new InvalidOperationException("Partial update-all.");
    Frame("finding-updates");
    Click("section-Installed");
    initial.InstalledMods = rows.Select((row, i) => Loaded(row, i, local)).ToArray();
    dialog.Receive(initial);
    if (compact) Click("installed:example0");
    Frame("installed");
    if (dialog.SingleComposer.GetElement("check") is null || dialog.SingleComposer.GetElement("update-all") is not null)
        throw new InvalidOperationException("Installed needs a single review action.");
    Click("comments");
    Frame("comments-loading");
    commentRequest.SetResult(fixture);
    host.FlushMainThreadTasks();
    Frame("comments");
    Click("page-next");
    Frame("comments-last");
    Click("comments-back");
    if (dialog.SingleComposer.GetElement("check") is null) throw new InvalidOperationException("Lost selection.");
    if (compact) Click("installed-back");
    Click("installed:example2");
    Frame("unavailable");
    if (compact) Click("installed-back");
    Click("updates-filter");
    if (dialog.SingleComposer.GetElement("update-all") is null) throw new InvalidOperationException("Missing update-all.");
    Frame("updates");
    if (compact) Click("installed:example0");
    Click("comments");
    Click("comments-back");
    if (compact) Click("installed-back");
    if (dialog.SingleComposer.GetElement("update-all") is null) throw new InvalidOperationException("Lost Updates view.");
    Click("section-Browse");
    if (searches.Dequeue() is not { Page: 1, Cursor: "", HasCatalogFilters: false })
        throw new InvalidOperationException("Browse must start at the first page.");
    dialog.SetBusy("browse");
    Frame("browse-loading");
    var titles = new[] { "Hearth and Home", "Potter’s Tools", "Mossy Stones", "Rope Bridges", "Village Lamps",
        "Winter Clothing", "Travel Journal", "Forest Paths", "Charcoal Baskets", "Market Days", "Knotted Nets", "Millstones" };
    var page = new UpdateResponse
    {
        Action = "browse", Allowed = true, CatalogPage = 1, CatalogTotal = -1, CatalogHasMore = true,
        CatalogTags = [new() { Id = 1, Name = "Building" }], GameVersions = ["1.22.7"], NextCursor = "second",
        Catalog = titles.Select((title, i) => new CatalogEntry
        {
            Id = i == 3 ? "example3" : "building" + i, Name = title, Author = i % 2 == 0 ? "Hazel" : "Moss",
            Side = i == 2 ? "client" : "both", Category = "m", Downloads = 742, Follows = 14,
            Summary = "Handcrafted furnishings and storage for a cozy home.", Tags = ["Building", "Decorative"]
        }).ToArray()
    };
    dialog.Receive(page);
    Frame("browse");
    page.Catalog[0].Thumbnail = "https://moddbcdn.vintagestory.at/preview.png";
    dialog.Redraw();
    Frame("browse-artwork-loading");
    Click("page-next");
    if (searches.Dequeue() is not { Page: 2, Cursor: "second", HasCatalogFilters: true })
        throw new InvalidOperationException("Next must reuse the filter lists and include the last bookmark.");
    dialog.SetBusy("browse");
    Frame("browse-next-loading");
    dialog.Receive(new UpdateResponse
    {
        Action = "browse", Allowed = true, CatalogPage = 2, CatalogTotal = 14,
        Catalog = [new() { Id = "~example", Category = "link", Name = "Old Field Guide",
            Url = "https://mods.vintagestory.at/example", Summary = "ModDB couldn’t confirm this listing. Open the ModDB page to see details." },
            new() { Id = "woodbowls", Name = "Wooden Bowls", Author = "Alder", Side = "both", Category = "m" }]
    });
    Frame("browse-last");
    if (compact) Click("catalog:~example");
    if (dialog.SingleComposer.GetElement("catalog-versions") is not null ||
        dialog.SingleComposer.GetElement("catalog-url") is null) throw new InvalidOperationException("Unverified card actions.");
    Frame("browse-link");
    if (compact) Click("back-to-catalog");
    Click("page-prev");
    if (searches.Dequeue() is not { Page: 1, Cursor: "", HasCatalogFilters: true } || searches.Count > 0)
        throw new InvalidOperationException("Previous must return to the original page.");
    dialog.Receive(page);
    Click("guide");
    Frame("guide");
    Click("guide-basic");
    if (searches.Dequeue() is not { Page: 1, Cursor: "", Contributor: "BASIC", SearchText: "",
            Sort: "Downloads", AllGameVersions: true, Ascending: false } || searches.Count > 0)
        throw new InvalidOperationException("Mods by BASIC must open an ordinary author search on its first page.");
    dialog.Receive(new UpdateResponse
    {
        Action = "browse", Allowed = true, CatalogPage = 1, CatalogTotal = 1,
        Catalog = [new() { Id = "thebasics", Name = "The BASICs", Author = "BASIC", Category = "m",
            Side = "both", Summary = "Proximity chat, roleplay tools and server utilities." }]
    });
    Frame("basic");
    Click("catalog-reset");
    if (searches.Dequeue() is not { Page: 1, Cursor: "", Contributor: "", AllGameVersions: false })
        throw new InvalidOperationException("Reset must remove the author and restore the running game version.");
    dialog.Receive(page);

    // Remove, Disable and Enable. Rows 1, 4, 5 and 6 show the four load states.
    Click("section-Installed");
    foreach (var (id, name, buttons) in new[] { ("example1", "row-enabled", "mod-disable"), ("example4", "row-disabled", "mod-enable"),
        ("example5", "row-disabled-next", "mod-enable"), ("example6", "row-enabled-next", "mod-disable") })
    {
        if (compact && dialog.SingleComposer.GetElement("installed-back") is not null) Click("installed-back");
        Click("installed:" + id);
        if (dialog.SingleComposer.GetElement(buttons) is null || dialog.SingleComposer.GetElement("mod-remove") is null
            || dialog.SingleComposer.GetElement(buttons == "mod-enable" ? "mod-disable" : "mod-enable") is not null)
            throw new InvalidOperationException("Wrong row actions for " + id);
        Frame(name);
    }
    // Installed 1.2.0 loads, but the list still names another version. Disable, Unblock and Remove share the row.
    var stale = initial.InstalledMods[1];
    stale.CanEnable = true;
    if (compact) Click("installed-back");
    Click("installed:example1");
    if (new[] { "mod-disable", "mod-enable", "mod-remove" }.Any(key => dialog.SingleComposer.GetElement(key) is null))
        throw new InvalidOperationException("A stale entry needs Disable, Unblock and Remove.");
    Frame("row-stale-entry");
    Click("mod-enable");
    Frame("confirm-unblock");
    Click("decision-cancel");
    stale.CanEnable = false;
    if (compact) Click("installed-back");
    Click("installed:example6");
    Click("mod-disable");
    Frame("confirm-disable-pending");
    Click("decision-cancel");
    if (compact) Click("installed-back");
    Click("installed:example4");
    Click("mod-enable");
    Frame("confirm-enable");
    Click("decision-cancel");
    if (compact) Click("installed-back");
    Click("installed:example1");
    Click("mod-disable");
    Frame("confirm-disable");
    Click("decision-apply");
    if (switches.Dequeue() is not { Action: "disable", ModId: "example1", Version: "1.2.0", ReleaseId: 0 } || switches.Count > 0)
        throw new InvalidOperationException("Disable must name the installed version.");
    dialog.Receive(new UpdateResponse
    {
        Action = "disable", Allowed = true, InstalledMods = initial.InstalledMods,
        Text = "Required by Orchard Almanac, Rope Bridges. Disable or remove those mods first.",
        Presentation = new UpdatePresentation { Heading = "Can’t disable", Context = "Pit Kiln Shelves  ·  1.2.0",
            Summary = "Required by Orchard Almanac, Rope Bridges. Disable or remove those mods first." }
    });
    Frame("refused");
    // A mod disabled from Updates leaves that list. The footer reports the result and the next row takes focus.
    if (compact) Click("installed-back");
    Click("updates-filter");
    Click("installed:example0");
    Click("mod-disable");
    Click("decision-apply");
    if (switches.Dequeue() is not { Action: "disable", ModId: "example0" } || switches.Count > 0)
        throw new InvalidOperationException("Disable must name the selected update.");
    var off = Loaded(rows[0], 5, local);
    dialog.Receive(new UpdateResponse
    {
        Action = "disable", Allowed = true, InstalledMods = [off, .. initial.InstalledMods.Skip(1)],
        Text = $"Orchard Almanac 1.2.0 disabled. The change takes effect on the next {(local ? "world load" : "server restart")}.",
        Presentation = new UpdatePresentation { Heading = off.State, Context = "Orchard Almanac  ·  1.2.0" }
    });
    if (dialog.SingleComposer.GetElement("installed:example0") is not null
        || dialog.SingleComposer.GetElement("installed:example3") is not { HasFocus: true })
        throw new InvalidOperationException("A mod disabled from Updates must hand focus to the next update.");
    Frame("updates-disabled");
    dialog.Receive(initial);
    Click("section-Installed");
    Click("installed:example3");
    Click("mod-remove");
    if (compact) Click("installed-back");
    Frame("removal-selected");
    Click("updates-filter");
    Click("update-all");
    Click("plan:example3");
    if (dialog.SingleComposer.GetElement("plan:example0") is null || dialog.SingleComposer.GetElement("review-draft") is not GuiElementControl { Enabled: false })
        throw new InvalidOperationException("Update all must keep the removal next to the updates.");
    Frame("changes-removal");
    dialog.Receive(new UpdateResponse
    {
        Action = "status", Allowed = true, TrialState = "Verified", TrialId = Guid.NewGuid().ToString("N"), IsPlan = true,
        Actions = ["arm", "recheck", "discard"], TrialSummary = "Changes verified  ·  2 changes",
        Presentation = new UpdatePresentation { Heading = "Changes verified", Context = "2 changes",
            Summary = "ZIP and dependency checks passed. The active Mods folder is unchanged. Loading moves each removed ZIP to backup before restart.",
            DetailsLabel = "Selected changes", Details = "example0 · 1.2.0 → 1.3.0 · ModDB 2000\nexample3 · 1.2.0 → Removed" },
        RecoveryInstructions = "1. Stop the server and pause automatic restarts.\n\nexample3\nRemoved mod. Restore if missing"
    });
    Frame("status-removal");
    Click("arm");
    Frame("confirm-removal");
    Click("decision-cancel");
    if (local)
    {
        dialog.Receive(new UpdateResponse
        {
            Action = "status", Allowed = true, TrialState = "Verified", TrialId = Guid.NewGuid().ToString("N"),
            Actions = ["arm", "recheck", "discard"], TrialSummary = "Orchard Almanac 1.2.0 → 1.3.0",
            Presentation = new UpdatePresentation { Heading = "Download verified", Context = "Orchard Almanac 1.2.0 → 1.3.0",
                Summary = "ZIP and dependency checks passed. The download is outside Mods." },
            RecoveryInstructions = "1. Exit Vintage Story completely.\n\n2. Restore the previous ZIP from the recovery folder."
        });
        Frame("verified");
        Click("recovery-guide");
        Frame("recovery");
        Click("close-recovery-guide");
        Click("arm");
        Frame("confirm");
    }
    if (host.UnsupportedCalls.Count > 0) throw new InvalidOperationException(string.Join(", ", host.UnsupportedCalls));
    dialog.TryClose();
}

// The same labels as UpdateDashboard.State: My Mods reads its list on every world load.
static InstalledModEntry Loaded(InstalledModEntry original, int index, bool local)
{
    var update = index is 0 or 3 or 7;
    var failed = index == 2;
    var next = local ? "on next world load" : "on next restart";
    var state = index switch { 4 => "Disabled", 5 => $"Disabled {next}", 6 => $"Enabled {next}", _ => "Enabled" };
    var disabled = index is 4 or 5;
    return new InstalledModEntry
    {
        Id = original.Id, Name = original.Name, Version = original.Version,
        Status = failed ? "Check failed" : update ? "Update available" : disabled ? "Blocked" : "Current",
        State = state, CanRemove = true, CanDisable = !disabled, CanEnable = disabled,
        AvailableVersion = update ? "1.3.0" : "", AvailableReleaseId = update ? 2000 + index : 0,
        ReleasePreview = update ? "Adds a seasonal calendar and a new orchard map." : "",
        InstalledReleaseId = failed ? 0 : 100 + index, Published = failed ? "" : "2026-10-08",
        InstalledNotes = failed ? "" : "The orchard journal now records each tree’s first harvest.\n\n" +
            "The calendar uses your world’s season length. Trees planted before this release keep their existing fruit.\n\n" +
            "Fixed a missing icon when a tree was too young to flower.",
        CheckedAt = "2026-12-10T12:00:00.0000000+00:00"
    };
}

// Hold image requests until the preview leaves the page. No request can reach ModDB.
sealed class DelayedArtwork : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        throw new InvalidOperationException("Unexpected completed preview download.");
    }
}
