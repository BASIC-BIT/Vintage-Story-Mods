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
        var roomy = bottom - top >= 385 && contentWidth > 525;
        top += roomy ? 13 : 0;
        Caption(composer, "Install or update server mods", Title(), x, top, contentWidth);
        top += 38;
        var steps = new (string Title, string Text)[]
        {
            ("1    Choose a version", "Check for updates in Installed or find new mods in Browse ModDB. Choose All versions to compare releases and see which ones work on this server."),
            ("2    Download and verify", "Download one mod from its release page. For several mods, select a version for each and open Changes. Downloads stay outside the active Mods folder."),
            ("3    Choose what loads on restart", "Save the recovery steps and back up the world. Once you confirm, the files are in place for the next restart. Restart the server through your host."),
            ("4    Keep changes or roll back", "Rejoin and open Update status. If the mods work, keep the changes. Otherwise roll back and restart. If startup fails, stop the server and follow your saved recovery steps.")
        };
        if (roomy)
        {
            foreach (var step in steps)
            {
                Caption(composer, step.Title, Body(Accent), x, top, contentWidth);
                top += 23;
                top = AddText(composer, step.Text, Detail(White), x, top, contentWidth, 46) + 13;
            }
        }
        else AddText(composer, string.Join("\n\n", steps.Select(step => $"{step.Title}\n{step.Text}")), Body(),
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
        composer.AddInset(ElementBounds.Fixed(x, y, width, 112), 2);
        Caption(composer, title, Body(Accent), x + 12, y + 9, width - 24);
        Caption(composer, first, Detail(White), x + 12, y + 36, width - 22);
        Caption(composer, second, Detail(White), x + 12, y + 59, width - 22);
        Caption(composer, third, Detail(White), x + 12, y + 82, width - 22);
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
        var text = prompt.Details.Length > 0 ? $"{prompt.Body}\n\n{prompt.Details}" : prompt.Body;
        AddText(composer, text, Body(), x, y, w, bottom - y - 54);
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

    private void AddPresentation(GuiComposer composer, UpdatePresentation content, double x, double top, double width,
        double bottom, double[]? color = null)
    {
        var height = bottom - top;
        if (height < 140)
        {
            AddText(composer, string.Join("\n", new[] { content.Heading, content.Context, content.Summary,
                content.DetailsLabel, content.Details }.Where(value => value.Length > 0)), Body(), x, top, width, height);
            return;
        }
        top = AddText(composer, content.Heading, Title(color), x, top, width, height >= 215 ? 58 : 32) + 3;
        top = AddText(composer, content.Context, Body(), x, top, width, height >= 215 ? 47 : 26) + 7;
        if (content.Details.Length == 0)
        {
            AddText(composer, content.Summary, Body(Muted), x, top, width, bottom - top);
            return;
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
