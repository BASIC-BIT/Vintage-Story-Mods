using Vintagestory.API.Client;

namespace BasicModManager;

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
                AddEmpty(composer, "Update status unavailable", "",
                    "Refresh", OpenTrial, top, width, bottom);
                return;
            }
            AddEmpty(composer, "No pending changes", "",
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
            Caption(composer, local ? "If Vintage Story won’t start" : "If the server won’t start", Title(), 0, top, width);
            top += 36;
            AddText(composer, recovery, Body(), 0, top, width, bottom - top);
            return;
        }

        var completed = OperatorView.Finished(trialState) || trialState == nameof(TrialPhase.Accepted);
        var narrow = width < 510;
        var label = OperatorView.RestartRequired(trialState, trial.Actions) ? "Restart required"
            : completed ? "Last change" : "Pending changes";
        Caption(composer, label, Detail(), 0, top + 7, width - (bottom - top < 190 && recovery.Length > 0 ? 202 : 102));
        Button(composer, "Refresh", OpenTrial, width - 92, top, 92, "refresh-trial");
        top += 43;
        var presentation = trial.Presentation ?? new UpdatePresentation
        {
            Heading = trial.TrialId.Length == 0 ? "Update status unavailable" : local ? "Your mod files" : "Server files",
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
        var icon = main == "arm" ? Icon.Download
            : actions.Contains("cancel") || trialState == nameof(TrialPhase.RollbackAwaitingRestart) ? Icon.Restart
            : main == "accept" || completed ? Icon.Check : Icon.Caution;
        AddPresentation(composer, presentation, 0, top, width, contentEnd,
            trial.Actions.Contains("accept") || completed && (trialState != nameof(TrialPhase.Accepted) || actions.Length > 0)
                ? Positive : Accent, icon);
        if (recoveryHeight > 0)
        {
            var y = actionY - extras - recoveryHeight;
            var right = width - 140;
            Button(composer, local ? "Recovery steps" : "Host recovery", ToggleRecovery, right - 151, y, 144, "recovery-guide");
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
            feedback = "Recovery steps copied.";
        }
        catch (Exception)
        {
            message = "Couldn’t copy. Open the recovery steps to read them.";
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
        // A removal moves its ZIP out of Mods to backup. Nothing new arrives for it.
        var removes = trial.IsPlan && OperatorView.HasRemoval(selection);
        var (title, body) = action switch
        {
            "arm" when local => ("Change this profile’s mods?",
                (removes ? "This moves the selected ZIPs into your Mods folder now, and each removed ZIP to backup."
                    : "This moves the selected ZIPs into your Mods folder now.")
                + " Exit Vintage Story and enter a world again to check them. Rolling back won’t restore your saved worlds."),
            "arm" => ("Load these changes on the next restart?",
                (trial.IsPlan ? "Only the selected ZIPs will change. Previous versions stay available for rollback."
                    : "This puts the verified ZIP in Mods now.")
                + (removes ? " Each removed ZIP moves to backup now and can be restored by rolling back." : "")
                + " Any restart can load the new files. Rolling back mod files won’t restore saved world data."),
            "accept" => ("Keep these changes?", (removes ? "The selected changes will stay in place." : "The new files will stay active.")
                + " You can roll back until you verify another change."),
            "rollback" => ("Restore the previous files?", OperatorView.RestoreNotice(trial.IsPlan, beforeRestart: false, local: local)),
            "discard" => (removes ? "Discard verified changes?" : "Discard verified files?", "Your installed mods stay as they are."),
            "cancel" => ("Undo changes before restart?", OperatorView.RestoreNotice(trial.IsPlan, beforeRestart: true, local: local)),
            "close-recovery" => ("Close recovery?", "BASIC Mod Manager will check the restored files. Check the startup log to confirm the mod started."),
            _ when trialState == nameof(TrialPhase.Arming) => ("Resume recovery?", "BASIC Mod Manager will check the recorded files and withdraw the interrupted change. The previous files stay in place."),
            _ => ("Resume recovery?", "BASIC Mod Manager will check the recorded files and finish the interrupted operation.")
        };
        return Ask(new Decision(title, body, selection, TrialLabels[action],
            () => id == trial?.TrialId && trial.Actions.Contains(action) && Request(action),
            action is "rollback" or "discard" or "cancel", action));
    }
}
