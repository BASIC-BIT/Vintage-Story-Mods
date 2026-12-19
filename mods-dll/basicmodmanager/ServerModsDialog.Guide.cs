using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private bool ToggleGuide()
    {
        filterRevision++;
        guide = !guide;
        focusAfterCompose = guide ? "guide-back" : "guide";
        Redraw();
        return true;
    }

    private bool BrowseBasic()
    {
        if (Busy) return false;
        ClearCatalog();
        filters.Contributor = "BASIC";
        catalogSort = "Downloads";
        allGameVersions = true;
        return SwitchSection(Section.Browse);
    }

    private void AddGuide(GuiComposer composer, double top, double width, double bottom)
    {
        var contentWidth = Math.Min(width, 660);
        var x = (width - contentWidth) / 2;
        var roomy = bottom - top >= 405 && contentWidth >= 580;
        top += roomy ? 6 : 0;
        Caption(composer, local ? "Manage mods on this computer" : "Install or update server mods", Title(), x, top, contentWidth);
        top += 38;
        var steps = local ? new (string Title, string Text)[]
        {
            ("Choose a version", "My Mods manages your profile’s Mods folder. Server downloads stay separate. Some mods also need a matching server."),
            ("Download and verify", "Choose mods you trust. Review Changes to check ZIPs and dependencies together before replacing any files."),
            ("Restart Vintage Story", "Save the recovery steps and back up your worlds. Confirm to move the ZIPs now, then quit the game and reopen it."),
            ("Keep changes or roll back", "Enter a world and check your mods. Use Status to keep or roll back. If startup fails, follow the saved recovery steps."),
            ("Remove, disable or enable", "Remove adds a mod to Changes. Its ZIP moves to backup when you load the changes. Disable and Enable change the game’s disabled list when you confirm. They apply on the next world load.")
        } : new (string Title, string Text)[]
        {
            ("Choose a version", "Review a release from Installed. Updates lists every available update. Browse ModDB finds new mods."),
            ("Download and verify", "Download from a release or review your selection in Changes. The server checks ZIPs and dependencies outside Mods. Only load mods you trust."),
            ("Load on next restart", "Save the recovery steps and back up the world. Confirm to put the files in place now. Restart the server through your host."),
            ("Keep changes or roll back", "Rejoin and check the mods. Open Status to keep changes or roll back and restart. If startup fails, stop the server and follow your saved recovery steps."),
            ("Remove, disable or enable", "Remove adds a mod to Changes. Its ZIP moves to backup when you load the changes. Disable and Enable change the server’s disabled list when you confirm. They apply on the next restart.")
        };
        if (roomy)
        {
            var h = Math.Floor((bottom - top - 46 - (steps.Length - 1) * 6) / steps.Length);
            for (var i = 0; i < steps.Length; i++)
            {
                RaisedPanel(composer, x, top, contentWidth, h, Icon.None, Accent, i + 1);
                Caption(composer, steps[i].Title, Body(Accent), x + 62, top + 4, contentWidth - 70);
                AddText(composer, steps[i].Text, Detail(White), x + 62, top + 25, contentWidth - 65, h - 27);
                top += h + 6;
            }
        }
        else AddText(composer, string.Join("\n\n", steps.Select((step, i) => $"{i + 1}. {step.Title}\n{step.Text}")), Body(),
            x, top, contentWidth, bottom - top - 46);
        var start = ShowingComments || section != Section.Installed || view != View.List || compactDetail ? null
            : HasTrial ? "View status" : draft.Count > 0 ? "Review changes"
            : installed.Length == 0 ? "Browse ModDB" : null;
        var back = ShowingComments ? "Back to comments" : view == View.Release ? "Back to release" : view == View.Versions ? "Back to versions"
            : section == Section.Browse ? "Back to browser" : section == Section.Trial ? "Back to status"
            : section == Section.Plan ? "Back to changes" : "Back to mods";
        Button(composer, back, ToggleGuide, x, bottom - 31, 153, "guide-back",
            start is null || contentWidth < 480 ? Style.Primary : Style.Secondary);
        // The author shortcut uses the same visible, removable contributor filter as any other search.
        // On the smallest layout the selected tab already provides the optional start action.
        var includeStart = start is not null && contentWidth >= 480;
        Button(composer, "Mods by BASIC", BrowseBasic, x + (includeStart ? (contentWidth - 150) / 2 : contentWidth - 150),
            bottom - 31, 150, "guide-basic", Style.Secondary);
        if (!includeStart || start is null) return;
        Button(composer, start, () =>
        {
            guide = false;
            if (HasTrial) return OpenTrial();
            if (draft.Count > 0) return SwitchSection(Section.Plan);
            return SwitchSection(Section.Browse);
        }, x + contentWidth - 153, bottom - 31, 153, "guide-start", Style.Primary);
    }

    private void AddEmpty(GuiComposer composer, string title, string content, string action, ActionConsumable apply,
        double top, double width, double bottom)
    {
        var space = bottom - top;
        if (space < 126)
        {
            AddText(composer, title + "\n" + content, Detail(White), 0, top, width, space - 39);
            Button(composer, action, apply, 0, bottom - 31, 164, "empty-action", Style.Primary);
            return;
        }
        var w = Math.Min(width, 520);
        var x = (width - w) / 2;
        top += Math.Max(0, (space - 185) * .38);
        top = AddText(composer, title, Title(), x, top, w, 51) + 6;
        top = AddText(composer, content, Body(), x, top, w, Math.Min(123, bottom - top - 41));
        Button(composer, action, apply, x, Math.Min(bottom - 31, top + 14), 164, "empty-action", Style.Primary);
    }

    private void AddDownload(GuiComposer composer, double width, double bottom)
    {
        var multiple = pending == "plan" && draft.Count > 1;
        var downloads = pending != "plan" || OperatorView.Downloads(draft.Values);
        var target = pending == "plan" && draft.Count > 0 ? OperatorView.SelectionCount(draft.Count)
            : review?.ReviewedTarget?.Label ?? Selected;
        var w = Math.Min(width, 570);
        var x = (width - w) / 2;
        var top = Math.Max(43, (bottom - 168) / 2);
        top = AddText(composer, downloads ? "Downloading and verifying…" : "Verifying changes…",
            Title(), x, top, w, 57) + 5;
        top = AddText(composer, target, Body(Positive), x, top, w, 46) + 12;
        var text = !downloads ? "Checking that no remaining mod requires a removed one."
            : multiple ? "Checking the ZIPs and their dependencies together."
            : "Checking the ZIP and its dependencies.";
        top = AddText(composer, text,
            Body(), x, top, w, bottom - top - 47);
        // Downloads continue in the background. This is the only control besides Close available in this state.
        composer.AddInteractiveElement(new Choice(capi, ElementBounds.Fixed(x, Math.Min(top + 16, bottom - 31), 172, 31),
            "Keep playing", "", Style.Secondary, null, () => TryClose()), "background");
    }

    private bool Ask(Decision prompt)
    {
        if (Busy) return false;
        decision = prompt;
        message = feedback = "";
        focusAfterCompose = "decision-cancel";
        Redraw();
        return true;
    }

    private bool CancelDecision()
    {
        focusAfterCompose = decision?.ReturnFocus;
        decision = null;
        Redraw();
        return true;
    }

    private void AddDecision(GuiComposer composer, Decision prompt, double width, double bottom)
    {
        var w = Math.Min(width, 620);
        var x = (width - w) / 2;
        var top = bottom > 400 ? 64 : 35;
        var y = AddText(composer, prompt.Title, Title(prompt.Caution ? Warning : Accent), x, top, w, 52) + 10;
        var room = bottom - y - 54;
        if (prompt.Details.Length > 0 && room >= 210)
        {
            var detailTop = AddText(composer, prompt.Body, Body(), x, y, w, room - 92) + 15;
            var icon = prompt.ReturnFocus is "rollback" or "cancel" ? Icon.Undo : prompt.Caution ? Icon.Caution : Icon.Package;
            var panel = RaisedPanel(composer, x, detailTop, w, 0, icon, prompt.Caution ? Warning : Accent);
            var end = AddText(composer, prompt.Details, Body(), x + 62, detailTop + 16, w - 62, bottom - detailTop - 84);
            panel.fixedHeight = Math.Max(56, end - detailTop + 13);
        }
        else
        {
            var text = prompt.Details.Length > 0 ? $"{prompt.Body}\n\n{prompt.Details}" : prompt.Body;
            AddText(composer, text, Body(), x, y, w, room);
        }
        Button(composer, "Cancel", CancelDecision, x, bottom - 36, 102, "decision-cancel");
        var confirmWidth = Math.Min(w - 116, 221);
        Button(composer, prompt.Confirm, () =>
        {
            if (decision != prompt || Busy) return false;
            decision = null;
            return prompt.Apply();
        }, x + w - confirmWidth, bottom - 36, confirmWidth,
            "decision-apply", prompt.Caution ? Style.Caution : Style.Primary);
    }

    private double AddModHeader(GuiComposer composer, string name, string meta,
        double x, double top, double width, double room)
    {
        var panel = room >= 180 ? RaisedPanel(composer, x, top, width, 0, Icon.Package, Accent) : null;
        var indent = panel is null ? 0 : 62;
        var y = AddText(composer, name, Title(), x + indent, top + (panel is null ? 0 : 7), width - indent,
            room < 165 ? 33 : 59);
        Caption(composer, meta, Detail(), x + indent, y, width - indent - 7);
        if (panel is null) return y + 29;
        panel.fixedHeight = y - top + 25;
        return y + 37;
    }

    private void AddPresentation(GuiComposer composer, UpdatePresentation content, double x, double top, double width,
        double bottom, double[]? color = null, Icon icon = Icon.None)
    {
        var height = bottom - top;
        if (height < 140)
        {
            AddText(composer, string.Join("\n", new[] { content.Heading, content.Context, content.Summary,
                content.DetailsLabel, content.Details }.Where(value => value.Length > 0)), Body(), x, top, width, height);
            return;
        }
        var start = top;
        var panel = icon != Icon.None && height >= (content.Details.Length > 0 ? 212 : 140)
            ? RaisedPanel(composer, x, top, width, 0, icon, color ?? Accent) : null;
        var indent = panel is null ? 0 : 62;
        var left = x + indent;
        var w = width - indent;
        if (panel is not null) top += 9;
        top = AddText(composer, content.Heading, Title(color), left, top, w, height >= 215 ? 58 : 32) + 3;
        top = AddText(composer, content.Context, Body(), left, top, w, height >= 215 ? 47 : 26) + 7;
        if (content.Details.Length == 0)
        {
            var end = AddText(composer, content.Summary, Body(Muted), left, top, w, bottom - top - (panel is null ? 0 : 7));
            if (panel is not null) panel.fixedHeight = Math.Max(56, end - start + 7);
            return;
        }
        if (panel is not null)
        {
            panel.fixedHeight = Math.Max(56, top - start + 1);
            top = start + panel.fixedHeight + 10;
        }
        var detailSpace = bottom - top;
        if (detailSpace < 105)
        {
            AddText(composer, $"{content.Summary}\n\n{content.DetailsLabel}\n{content.Details}",
                Detail(White), x, top, width, detailSpace);
            return;
        }
        top = AddText(composer, content.Summary, Detail(White), x, top, width, Math.Min(93, detailSpace - 70)) + 8;
        var notice = content.AdvisoryCount > 0 && content.ConflictCount == 0;
        if (notice)
            composer.AddStaticCustomDraw(ElementBounds.Fixed(x, top, 20, 20), (ctx, _, bounds) =>
                DrawIcon(ctx, Icon.Caution, bounds.drawX + bounds.OuterWidth / 2, bounds.drawY + bounds.OuterHeight / 2,
                    bounds.OuterWidth * .85, Warning));
        var offset = notice ? 24 : 0;
        Caption(composer, content.DetailsLabel, Body(notice ? Warning : Accent), x + offset, top, width - offset);
        top += 23;
        composer.AddInset(ElementBounds.Fixed(x, top, width, bottom - top), 2);
        AddText(composer, content.Details, Body(), x + 11, top + 7, width - 20, bottom - top - 14);
    }
}
