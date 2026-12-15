using ModDbUpdater;
using TheBasics.GuiPreview;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

// Render the shipping dialogs against deterministic local replies. No credentials, network or game
// process are involved. Run from the root with VINTAGE_STORY set to a full game installation.
var game = Environment.GetEnvironmentVariable("VINTAGE_STORY") ?? throw new InvalidOperationException("Set VINTAGE_STORY.");
var output = Path.GetFullPath(args.FirstOrDefault() ?? ".tmp/moddbupdater-preview");
var size = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 500;
if (size is < 8 or > 2000) throw new ArgumentOutOfRangeException(nameof(size), "Use 8 to 2000 rows.");
Directory.CreateDirectory(output);
foreach (var (mode, width, height, scale) in new[] { ("wide", 1080, 700, 1d), ("compact", 810, 900, 1.5d) })
{
    using var host = new PreviewHost(game, "mods-dll/thebasics/assets", width, height, scale);
    var api = host.Api;
    var queue = new Queue<UpdateRequest>();
    using var dialog = new ServerModsDialog(api, request =>
    {
        if (request.Action != "metadata") throw new InvalidOperationException("Unexpected preview action " + request.Action);
        queue.Enqueue(request);
        return true;
    });
    var compact = mode == "compact";
    void Save(string name)
    {
        var path = Path.Combine(output, mode + "-" + name + ".png");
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

    // Only the neighbouring game buttons are fixtures. The updater panel and placement are production code.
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
            b.OuterWidth / scale, b.OuterHeight / scale) ?? throw new InvalidOperationException("Pause panel unavailable.");
        using var panel = PauseMenu.ComposePanel(api, layout, () => true);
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
    if (compact) Click("installed-example0");
    dialog.PollMetadata(100);
    var pending = queue.Dequeue();
    var first = rows.Take(4).Select((row, i) => Loaded(row, i)).ToArray();
    dialog.ReceiveMetadata(new UpdateResponse { Action = "metadata", Allowed = true,
        Sequence = pending.Sequence, InstalledMods = first });
    dialog.PollMetadata(500);
    Frame("partial");
    if (compact) Click("installed-back");
    Click("updates-filter");
    if (dialog.SingleComposer.GetElement("update-all") is not null) throw new InvalidOperationException("Partial update-all.");
    Frame("finding-updates");
    Click("updates-filter");
    initial.InstalledMods = rows.Select(Loaded).ToArray();
    dialog.Receive(initial);
    if (compact) Click("installed-example0");
    Frame("installed");
    if (compact) Click("installed-back");
    Click("installed-example2");
    Frame("unavailable");
    if (compact) Click("installed-back");
    Click("updates-filter");
    if (dialog.SingleComposer.GetElement("update-all") is null) throw new InvalidOperationException("Missing update-all.");
    Frame("updates");
    if (host.UnsupportedCalls.Count > 0) throw new InvalidOperationException(string.Join(", ", host.UnsupportedCalls));
    dialog.TryClose();
}

static InstalledModEntry Loaded(InstalledModEntry original, int index)
{
    var update = index is 0 or 3 or 7;
    var failed = index == 2;
    return new InstalledModEntry
    {
        Id = original.Id, Name = original.Name, Version = original.Version,
        Status = failed ? "Check failed" : update ? "Update available" : "Current",
        AvailableVersion = update ? "1.3.0" : "", AvailableReleaseId = update ? 2000 + index : 0,
        ReleasePreview = update ? "Adds a seasonal calendar and a new orchard map." : "",
        InstalledReleaseId = failed ? 0 : 100 + index, Published = failed ? "" : "2026-10-08",
        InstalledNotes = failed ? "" : "The orchard journal now records each tree’s first harvest.\n\n" +
            "The calendar uses your world’s season length. Trees planted before this release keep their existing fruit.\n\n" +
            "Fixed a missing icon when a tree was too young to flower.",
        CheckedAt = "2026-12-10T12:00:00.0000000+00:00"
    };
}
