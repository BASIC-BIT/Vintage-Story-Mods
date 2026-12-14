using Vintagestory.API.Client;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog
{
    private static readonly IReadOnlyDictionary<string, string> TrialLabels = new Dictionary<string, string>
    {
        ["arm"] = "Load on next restart",
        ["recheck"] = "Verify again",
        ["cancel"] = "Undo changes",
        ["discard"] = "Discard",
        ["accept"] = "Keep changes",
        ["rollback"] = "Roll back",
        ["resume"] = "Resume recovery",
        ["close-recovery"] = "Close recovery"
    };

    private void AddTrial(GuiComposer composer, double top, double width, double bottom)
    {
        if (trial is null || trial.Text == "No pending update.")
        {
            if (Busy) return;
            if (trial is null)
            {
                AddEmpty(composer, "Check update status", "Refresh to see what the server will load on restart.",
                    "Refresh", OpenTrial, top, width, bottom);
                return;
            }
            AddEmpty(composer, "No pending changes",
                "After you download a mod, you’ll see what will load on restart and how to restore your files if the server can’t start.",
                draft.Count > 0 ? "Review changes" : "Find a release",
                () => SwitchSection(draft.Count > 0 ? Section.Plan : installed.Length > 0 ? Section.Installed : Section.Browse),
                top, width, bottom);
            Button(composer, "Refresh", OpenTrial, width - 92, top, 92, "refresh-trial");
            return;
        }
        var recovery = trial.RecoveryInstructions;
        if (recovery.Length == 0 && trial.Presentation?.DetailsLabel == "Host recovery")
            recovery = trial.Presentation.Details;
        if (recoveryOpen && recovery.Length > 0)
        {
            Button(composer, "Back to status", ToggleRecovery, 0, top, 130, "close-recovery-guide");
            Button(composer, "Copy steps", () => CopyRecovery(recovery), width - 133, top, 133, "copy-recovery", Style.Primary);
            top += 48;
            Caption(composer, "If the server won’t start", Title(), 0, top, width);
            top += 36;
            AddText(composer, recovery, Body(), 0, top, width, bottom - top);
            return;
        }

        var completed = OperatorView.Finished(trialState) || trialState == nameof(TrialPhase.Accepted);
        var narrow = width < 510;
        var label = completed ? "Last change" : trial.Actions.Contains("arm") ? "1 of 3   ·   Before restart"
            : trial.Actions.Contains("cancel") ? "2 of 3   ·   Restart"
            : trial.Actions.Contains("accept") ? "3 of 3   ·   Check mods" : "Server files";
        Caption(composer, label, Detail(), 0, top + 7, width - (bottom - top < 190 && recovery.Length > 0 ? 202 : 102));
        Button(composer, "Refresh", OpenTrial, width - 92, top, 92, "refresh-trial");
        top += 43;
        var presentation = trial.Presentation ?? new UpdatePresentation
        {
            Heading = trial.TrialId.Length == 0 ? "Refresh to check update status" : "Review the server files",
            Summary = trial.Text
        };
        if (presentation.DetailsLabel == "Host recovery")
            presentation = new UpdatePresentation
            {
                Heading = presentation.Heading,
                Context = presentation.Context,
                Summary = presentation.Summary
            };
        var actions = trial.Actions.Where(TrialLabels.ContainsKey).ToArray();
        var main = actions.FirstOrDefault(action => action is "arm" or "accept" or "resume" or "close-recovery");
        var other = actions.Where(action => action != main).OrderBy(action => action == "recheck").ToArray();
        var actionY = actions.Length > 0 || completed ? bottom - 31 : bottom;
        var extras = narrow && main is not null && other.Length > 1 ? 37 : 0;
        var recoveryHeight = recovery.Length == 0 ? 0 : 49;
        var contentEnd = actionY - extras - recoveryHeight - 8;
        if (contentEnd - top < 65 && recoveryHeight > 0)
        {
            recoveryHeight = 0;
            contentEnd += 49;
            Button(composer, "Recovery", ToggleRecovery, width - 194, top - 43, 95, "recovery-guide");
        }
        var showSteps = !trial.IsPlan && presentation.Details.Length == 0
            && contentEnd - top >= 260 && width >= 600 && (main is "arm" or "accept" || actions.Contains("cancel"));
        var icon = main == "arm" ? Icon.Download
            : actions.Contains("cancel") || trialState == nameof(TrialPhase.RollbackAwaitingRestart) ? Icon.Restart
            : main == "accept" || completed ? Icon.Check : Icon.Caution;
        AddPresentation(composer, presentation, 0, top, width, showSteps ? contentEnd - 126 : contentEnd,
            trial.Actions.Contains("accept") || completed && (trialState != nameof(TrialPhase.Accepted) || actions.Length > 0)
                ? Positive : Accent, icon);
        if (showSteps) AddTrialChecklist(composer, width, contentEnd - 112, main);
        if (recoveryHeight > 0)
        {
            var y = actionY - extras - recoveryHeight;
            var right = width - 140;
            if (width > 596)
                Caption(composer, main == "arm" || actions.Contains("cancel")
                    ? "Save these steps before restarting." : "Keep these steps in case the server won’t start.",
                    Detail(), 0, y + 7, width - 309);
            Button(composer, "Host recovery", ToggleRecovery, right - 151, y, 144, "recovery-guide");
            Button(composer, "Copy steps", () => CopyRecovery(recovery), right, y, 140, "copy-recovery");
        }

        for (var i = 0; i < other.Length; i++)
        {
            var action = other[i];
            var w = narrow ? 111 : 138;
            var title = action == "discard" && !trial.IsPlan ? "Discard ZIP" : TrialLabels[action];
            Button(composer, title, () => ConfirmTrial(action), i * (w + 8), actionY - extras, w,
                action, action == "recheck" ? Style.Secondary : Style.Caution);
        }
        if (main is not null)
            Button(composer, TrialLabels[main], () => ConfirmTrial(main), width - 193, actionY, 193, main, Style.Primary);
        else if (completed)
            Button(composer, draft.Count > 0 ? "Review changes" : "View installed",
                () => SwitchSection(draft.Count > 0 ? Section.Plan : Section.Installed), width - 146, bottom - 31, 146, "trial-done");
    }

    private static void AddTrialChecklist(GuiComposer composer, double width, double y, string? main)
    {
        var (heading, first, second, third) = main switch
        {
            "arm" => ("What happens next",
                "Once you confirm, the verified ZIP goes into Mods immediately.",
                "Restart the server from your host when you’re ready.",
                "Rejoin and open Server Mods to keep the change or roll back."),
            "accept" => ("Before you decide",
                "Check that the updated features work as expected.",
                "Check the server log for new errors.",
                "Rollback restores mod files. Saved world data needs a separate backup."),
            _ => ("Before and after restart",
                "You can undo these changes until the server restarts.",
                "If startup fails, stop the server and use the saved recovery steps.",
                "After startup, rejoin and check that the mod works.")
        };
        AddSteps(composer, heading, first, second, third, 0, y, width);
    }

    private bool ToggleRecovery()
    {
        recoveryOpen = !recoveryOpen;
        feedback = "";
        focusAfterCompose = recoveryOpen ? "close-recovery-guide" : "recovery-guide";
        Redraw();
        return true;
    }

    private bool CopyRecovery(string recovery)
    {
        try
        {
            capi.Forms.SetClipboardText(recovery);
            feedback = "Recovery steps copied. Save them outside the game.";
        }
        catch (Exception)
        {
            message = "Couldn’t copy. Open Host recovery to read the steps.";
        }
        focusAfterCompose = "copy-recovery";
        Redraw();
        return true;
    }

    private bool ConfirmTrial(string action)
    {
        if (trial is null || !trial.Actions.Contains(action) || trial.TrialId.Length == 0) return false;
        if (action == "recheck") return Request(action);
        var id = trial.TrialId;
        var selection = OperatorView.TrialSelection(trial, action);
        var (title, body) = action switch
        {
            "arm" => ("Load these changes on the next restart?",
                "This puts the files in place now. Any restart can load them. Keep a restorable backup and the recovery steps where you can reach them if the server won’t start."),
            "accept" => ("Keep these changes?", "The new files will stay active. You can roll back until you verify another download."),
            "rollback" => ("Restore the previous files?", OperatorView.RestoreNotice(trial.IsPlan, beforeRestart: false)),
            "discard" => ("Discard verified files?", "Your installed mods stay as they are. You can download these versions again later."),
            "cancel" => ("Undo changes before restart?", OperatorView.RestoreNotice(trial.IsPlan, beforeRestart: true)),
            "close-recovery" => ("Close recovery?", "The updater will check the restored files. Check the server log to confirm the mod started."),
            _ => ("Resume recovery?", "The updater will check the recorded files and finish the interrupted operation.")
        };
        return Ask(new Decision(title, body, selection, TrialLabels[action],
            () => id == trial?.TrialId && trial.Actions.Contains(action) && Request(action),
            action is "rollback" or "discard" or "cancel", action));
    }
}
