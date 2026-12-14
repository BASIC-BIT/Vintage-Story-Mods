using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ModDbUpdater;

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

    private void AddGuide(GuiComposer composer, double top, double width, double bottom)
    {
        var contentWidth = Math.Min(width, 660);
        var x = (width - contentWidth) / 2;
        var roomy = bottom - top >= 405 && contentWidth >= 580;
        top += roomy ? 6 : 0;
        Caption(composer, "Install or update server mods", Title(), x, top, contentWidth);
        top += 38;
        var steps = new (string Title, string Text)[]
        {
            ("Choose a version", "Check for updates in Installed or find a mod in Browse ModDB. Open All versions to compare releases for this server."),
            ("Download and verify", "Download from a release page, or select one version per mod and open Changes. The server checks the files outside the Mods folder."),
            ("Load on next restart", "Save the recovery steps and back up the world. Confirm to put the files in place now. Restart the server through your host."),
            ("Keep changes or roll back", "Rejoin and check the mods. Open Update status to keep changes or roll back and restart. If startup fails, stop the server and follow your saved recovery steps.")
        };
        if (roomy)
        {
            var h = Math.Floor((bottom - top - 46 - 3 * 6) / 4);
            for (var i = 0; i < steps.Length; i++)
            {
                Panel(composer, x, top, contentWidth, h, Icon.None, Accent, i + 1);
                Caption(composer, steps[i].Title, Body(Accent), x + 62, top + 7, contentWidth - 70);
                AddText(composer, steps[i].Text, Detail(White), x + 62, top + 30, contentWidth - 65, h - 34);
                top += h + 6;
            }
        }
        else AddText(composer, string.Join("\n\n", steps.Select((step, i) => $"{i + 1}. {step.Title}\n{step.Text}")), Body(),
            x, top, contentWidth, bottom - top - 46);
        var start = section != Section.Installed || view != View.List || compactDetail ? null
            : HasTrial ? "View status" : draft.Count > 0 ? "Review changes"
            : installed.Length == 0 ? "Browse ModDB" : installed.Any(OperatorView.Unchecked) ? "Check all" : null;
        var back = view == View.Release ? "Back to release" : view == View.Versions ? "Back to versions"
            : section == Section.Browse ? "Back to browser" : section == Section.Trial ? "Back to status"
            : section == Section.Plan ? "Back to changes" : "Back to mods";
        Button(composer, back, ToggleGuide, x, bottom - 31, 153, "guide-back",
            start is null ? Style.Primary : Style.Secondary);
        if (start is null) return;
        Button(composer, start, () =>
        {
            guide = false;
            if (HasTrial) return OpenTrial();
            if (draft.Count > 0) return SwitchSection(Section.Plan);
            if (installed.Length == 0) return SwitchSection(Section.Browse);
            SwitchSection(Section.Installed);
            ResetFilters();
            return Request("checkall");
        }, x + contentWidth - 153, bottom - 31, 153, "guide-start", Style.Primary);
    }

    private static void AddSteps(GuiComposer composer, string title, string first, string second, string third,
        double x, double y, double width)
    {
        var bounds = ElementBounds.Fixed(x, y, width, 112);
        composer.AddInset(bounds, 2)
            .AddStaticCustomDraw(bounds, (ctx, _, b) =>
            {
                var unit = GuiElement.scaled(1d);
                for (var i = 0; i < 3; i++)
                    Badge(ctx, b.drawX + 22 * unit, b.drawY + (44 + i * 23) * unit, 18 * unit, Accent, Icon.None, i + 1);
            });
        Caption(composer, title, Body(Accent), x + 12, y + 9, width - 24);
        Caption(composer, first, Detail(White), x + 39, y + 36, width - 49);
        Caption(composer, second, Detail(White), x + 39, y + 59, width - 49);
        Caption(composer, third, Detail(White), x + 39, y + 82, width - 49);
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
        var target = pending == "plan" && draft.Count > 0 ? OperatorView.SelectionCount(draft.Count)
            : review?.ReviewedTarget?.Label ?? Selected;
        var w = Math.Min(width, 570);
        var x = (width - w) / 2;
        var top = Math.Max(43, (bottom - 168) / 2);
        top = AddText(composer, "Downloading and verifying…",
            Title(), x, top, w, 57) + 5;
        top = AddText(composer, target, Body(Positive), x, top, w, 46) + 12;
        var text = multiple ? "The server is checking the ZIPs and their dependencies together."
            : "The server is checking this ZIP and its dependencies.";
        top = AddText(composer, text + " You can keep playing and check Update status when you return.",
            Body(), x, top, w, bottom - top - 47);
        // Downloads continue on the server. This is the only control besides Close available in this state.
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
            var panel = Panel(composer, x, detailTop, w, 0, icon, prompt.Caution ? Warning : Accent);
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
        var panel = room >= 180 ? Panel(composer, x, top, width, 0, Icon.Package, Accent) : null;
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
            ? Panel(composer, x, top, width, 0, icon, color ?? Accent) : null;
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
        Caption(composer, content.DetailsLabel, Body(Accent), x, top, width);
        top += 23;
        composer.AddInset(ElementBounds.Fixed(x, top, width, bottom - top), 2);
        AddText(composer, content.Details, Body(), x + 11, top + 7, width - 20, bottom - top - 14);
    }
}
