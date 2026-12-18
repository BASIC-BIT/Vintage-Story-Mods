namespace BasicModManager;

// Disable and enable change the game's own list, never a file. They are not journaled.
internal sealed partial class UpdaterService
{
    private async Task<UpdaterResult> Switch(Inventory inventory, UpdateRequest request, string[] pending,
        bool awaitingRestart, DisabledListEditor? editor)
    {
        var (id, enable) = (request.ModId, request.Action == "enable");
        UpdaterResult Refuse(string reason) => new(reason, Presentation: new UpdatePresentation
        {
            Heading = enable ? "Can’t enable" : "Can’t disable",
            Summary = reason
        });
        if (editor is null)
            return Refuse("This game version doesn’t let mods change the server’s disabled list. Edit DisabledMods in serverconfig.json with the server stopped.");
        try
        {
            CheckPermittedMod(inventory, id, removal: true);
        }
        catch (InvalidOperationException error)
        {
            return Refuse(error.Message);
        }
        var copies = inventory.Mods.Where(mod => mod.Id == id).ToArray();
        // Remove refuses an ID with several copies too, so only a manual move can settle which one stays.
        if (copies.Length > 1)
            return Refuse($"More than one installed mod uses the ID {id}. {(inventory.Local ? "Exit Vintage Story" : "Stop the server")} and move the extra copy out of its mod folder by hand.");
        if (copies.SingleOrDefault() is not { } mod || !enable && mod.Version != request.Version)
            return Refuse($"{id} is not installed here or changed since review. Refresh Installed and select it again.");
        if (!mod.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            || !Paths.Comparer.Equals(Path.GetDirectoryName(mod.Path), Path.Combine(inventory.DataPath, "Mods")))
            return Refuse($"{mod.Name} is outside the data Mods folder. Only ZIPs in that folder can be switched.");
        if (pending.Contains(id))
            return Refuse($"{mod.Name} is part of an unfinished change. Finish or undo it in Status first.");
        // The audit below can't see what loads next until that change is kept or undone.
        if (awaitingRestart)
            return Refuse("A change is waiting for a restart. Finish or undo it in Status before you disable or enable mods.");

        var label = $"{mod.Name} {mod.Version}";
        if (enable ? !DisabledList.Mentions(inventory.Disabled, id) : DisabledList.Disables(inventory.Disabled, id, mod.Version))
            return Current(inventory, mod, enable ? $"{label} isn’t disabled." : $"{label} is already disabled.");
        bool Edit(List<string> entries) => enable ? DisabledList.Enable(entries, id) : DisabledList.Disable(entries, id, mod.Version);
        var entries = inventory.Disabled.ToList();
        Edit(entries);

        // Audit the next load: every copy the new list leaves enabled loads, running now or not.
        var next = inventory with { Disabled = entries.ToArray(), Mods = inventory.Mods.Select(item => item with { Ready = true }).ToArray() };
        if (!enable)
        {
            var dependants = UpdatePlanner.Validate(next, [], [id]).Issues
                .Where(issue => issue.Kind == UpdatePlanIssueKind.RemovedDependency).Select(issue => issue.ModId).Distinct().ToArray();
            if (dependants.Length > 0)
                return Refuse($"Required by {string.Join(", ", dependants)}. Disable or remove those mods first.");
        }
        else if (UpdatePlanner.Inspect(next).Issues.Where(issue => issue.ModId == id && issue.DependencyId is not null)
                .Select(issue => issue.Message).Distinct().ToArray() is { Length: > 0 } missing)
            return Refuse(string.Join('\n', missing));

        bool? changed;
        try
        {
            changed = await editor(Edit);
        }
        catch (TimeoutException busy)
        {
            // The editor withdrew the queued edit, so the list is exactly as it was.
            return Refuse(busy.Message);
        }
        if (changed is null) return new(inventory.Denied);
        var after = inventory with { Disabled = entries.ToArray() };
        if (changed == false)
            return Current(after, mod, enable ? $"{label} isn’t disabled." : $"{label} is already disabled.");
        var timing = UpdateDashboard.State(after, mod) is "Enabled" or "Disabled" ? "No restart is needed."
            : inventory.Local ? "The change takes effect on the next world load." : "The change takes effect on the next server restart.";
        return Current(after, mod, $"{label} {(enable ? "enabled" : "disabled")}. {timing}");
    }

    private UpdaterResult Current(Inventory inventory, Installed mod, string text) => new(text,
        InstalledMods: dashboard.Snapshot(WithPending(inventory), queueDetails: true),
        Presentation: new UpdatePresentation
        {
            Heading = UpdateDashboard.State(inventory, mod),
            Context = $"{mod.Name}  ·  {mod.Version}",
            Summary = text
        });
}
