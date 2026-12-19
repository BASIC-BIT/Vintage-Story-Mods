using System.IO.Compression;
using System.Text.Json;
using ProperVersion;

namespace BasicModManager;

// Loaded is false for a ZIP found on disk that the running loader skipped, such as a disabled one.
internal sealed record Installed(string Id, string Name, string Version, string Side, string Path,
    KeyValuePair<string, string>[] Dependencies, bool Ready, bool Loaded = true);

// The owning process chooses the target. It is never a field in the network protocol.
internal enum ModTarget { Server, Client }

internal sealed record Inventory(Installed[] Mods, string[] Roots, string[] Disabled, string[] Pins,
    string DataPath, string Game, bool Ready, int SkippedEntries, ModTarget Target = ModTarget.Server)
{
    // IDs active only in a server download or another search root must not be installed over.
    internal string[] OtherSources { get; init; } = [];
    // IDs in an unfinished file change. Installed rows offer them no actions.
    internal string[] Pending { get; init; } = [];
    // The disabled list the loader read at world load or server boot. Only its entries can be enabled pending a load.
    internal string[] LoadDisabled { get; init; } = [];
    internal bool Local => Target == ModTarget.Client;
    internal string Machine => Local ? "game" : "server";
    internal string Denied => Local ? "The world closed. Reopen My Mods to check your files." : "Server control permission is required.";
    internal string StatePath => Path.GetFullPath(Path.Combine(DataPath, "ModConfig",
        Local ? "basicmodmanager-client" : UpdaterService.ModId));
    internal bool CanLoad(string side) => side == "universal" || side == (Local ? "client" : "server");

    internal void RequireProfileRoot()
    {
        if (Local && (Roots.Length != 1 || !Paths.Comparer.Equals(Roots[0], Path.GetFullPath(Path.Combine(DataPath, "Mods")))))
            throw new InvalidOperationException("My Mods can only manage this profile’s Mods folder.");
    }

    internal Installed? Find(string id)
    {
        var matching = Mods.Where(mod => mod.Id == id).ToArray();
        if (matching.Length <= 1) return matching.FirstOrDefault();
        var running = matching.Where(mod => mod.Ready).ToArray();
        return running.Length == 1 ? running[0] : null;
    }
    internal bool InRoots(string path) => Roots.Any(root =>
        Paths.Comparer.Equals(path, root) || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            Paths.Comparison));
}

// The last scanned inventory, shared by workers. Read the generation before reading the server,
// and a store is dropped if a list or file change invalidated the cache since.
internal sealed class InventoryCache
{
    private readonly Lock gate = new();
    private Inventory? value;
    private long generation;

    internal (Inventory? Value, long Generation) Read()
    {
        lock (gate) return (value, generation);
    }

    internal void Store(long readAt, Inventory inventory)
    {
        lock (gate) if (readAt == generation) value = inventory;
    }

    internal void Invalidate()
    {
        lock (gate) (value, generation) = (null, generation + 1);
    }
}

internal sealed record UpdaterResult(string Text, string[]? Actions = null, int ReleaseId = 0,
    Guid TrialId = default, InstalledModEntry[]? InstalledMods = null, UpdatePresentation? Presentation = null,
    ModVersionEntry[]? Releases = null, string TrialSummary = "", string RecoveryInstructions = "",
    CatalogEntry[]? Catalog = null, CatalogTag[]? CatalogTags = null, CatalogEntry? CatalogDetail = null,
    int CatalogPage = 0, int CatalogTotal = 0, bool CatalogHasMore = false, bool CatalogTruncated = false,
    ChangeTarget? ReviewedTarget = null, string TrialState = "", string GameVersion = "",
    string InventoryWarning = "", bool IsPlan = false, string[]? GameVersions = null, string NextCursor = "");

internal sealed partial class UpdaterService : IDisposable
{
    internal const string ModId = "basicmodmanager";
    // The unpublished ModDB Updater preview used this ID. Never change it, as with ModId.
    internal const string LegacyModId = "moddbupdater";
    private readonly Guid boot = Guid.NewGuid();
    private readonly ModDb modDb;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim mutex = new(1);
    private readonly UpdateDashboard dashboard;

    internal UpdaterService(HttpMessageHandler? handler = null)
    {
        modDb = new ModDb(handler);
        dashboard = new UpdateDashboard(modDb);
    }

    // The editor changes the game's own disabled list. Null means this game hides it.
    internal async Task<UpdaterResult> Execute(Inventory inventory, UpdateRequest request,
        Guid trialId, Func<Task<bool>> mayMutate, DisabledListEditor? editor = null)
    {
        var (action, id, releaseId) = (request.Action, request.ModId, request.ReleaseId);
        inventory.RequireProfileRoot();
        var directory = inventory.StatePath;
        if (action == "metadata")
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(36));
            var details = await dashboard.Lookup(WithPending(inventory), request.LookupIds, timeout.Token, retry: id.Length > 0);
            return new("", InstalledMods: details);
        }
        if (action is "installed" or "checkall" or "check")
        {
            inventory = WithPending(inventory);
            using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            check.CancelAfter(TimeSpan.FromMinutes(2));
            var rows = action == "installed" ? dashboard.Snapshot(inventory, queueDetails: true)
                : await dashboard.Refresh(inventory, check.Token, action == "check" ? id : null);
            var text = string.Join('\n', rows.Where(row => action != "check" || row.Id == id).Select(row =>
                $"{row.Label} · {row.Status}" + (OperatorView.Switched(row) ? $" · {row.State}" : "")));
            var warning = inventory.SkippedEntries > 0
                ? $"Missing metadata for {inventory.SkippedEntries} entries. Check the {inventory.Machine} log." : "";
            if (warning.Length > 0) text += $"\n{warning}";
            var trialInfo = TrialBanner(inventory, directory);
            return new UpdaterResult(text, InstalledMods: rows, TrialSummary: trialInfo.Summary,
                Presentation: Compatibility.Audit(inventory),
                TrialState: trialInfo.State, GameVersion: inventory.Game, InventoryWarning: warning);
        }
        if (!mutex.Wait(0)) return new("Another mod update is in progress. Please wait for it to finish.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(action is "download" or "install" or "plan" ? TimeSpan.FromMinutes(12) : TimeSpan.FromMinutes(2));
            var cancel = timeout.Token;
            if (action is "browse" or "details")
            {
                var trialInfo = TrialBanner(inventory, directory);
                return (await Browse(inventory, request, cancel)) with
                { TrialSummary = trialInfo.Summary, TrialState = trialInfo.State, GameVersion = inventory.Game };
            }
            if (action is "review" or "versions")
            {
                var local = inventory.Find(id);
                if (local is null && inventory.Mods.Any(mod => mod.Id == id))
                    throw new InvalidOperationException("The enabled mod has an ambiguous loaded source.");
                if (inventory.Local && (inventory.OtherSources.Contains(id) || local is { Ready: false }))
                    return new("This mod isn’t active from this profile’s Mods folder. Check your installed mods or open a different world.");
                var releases = await modDb.Releases(id, local?.Version, inventory.Game, cancel, inventory.Target);
                var name = local?.Name ?? (releases.Name.Length == 0 || releases.Name == id ? id : $"{releases.Name} ({id})");
                var (options, advisory, catalog) = releases;
                if (action == "versions")
                {
                    var versions = catalog.Select(item => new ModVersionEntry
                    {
                        Id = item.Release.Id,
                        Version = item.Release.Version,
                        Status = releases.Downgrades.Any(release => release.Id == item.Release.Id)
                            ? "Compatible downgrade" : item.BlockReason ?? (local is null ? "Compatible install" : "Compatible update")
                    }).ToArray();
                    var text = versions.Length == 0 ? "No public releases found on ModDB."
                        : string.Join('\n', versions.Select(entry => $"{entry.Version} (release {entry.Id}) · {entry.Status}"));
                    return new(text, Presentation: new UpdatePresentation
                    {
                        Heading = "All versions",
                        Context = local is null ? name : $"{name}  ·  Installed {local.Version}",
                        Summary = versions.Length == 0 ? text : ""
                    }, Releases: versions);
                }

                var selected = releaseId == 0 ? options.FirstOrDefault() : options.FirstOrDefault(x => x.Id == releaseId);
                var downgrade = releaseId == 0 ? null : releases.Downgrades.FirstOrDefault(x => x.Id == releaseId);
                if (selected is null && downgrade is null)
                {
                    if (releaseId != 0)
                    {
                        var listing = catalog.FirstOrDefault(item => item.Release.Id == releaseId);
                        if (listing is null) return new("The requested release is no longer listed for this mod.");
                        var mismatch = listing.BlockReason is "Different game version" or "Game version unlisted";
                        var tags = UpdateDashboard.ListedVersions(listing.Tags);
                        var unavailable = new UpdatePresentation
                        {
                            Heading = mismatch ? "Game version mismatch" : "Release details",
                            Context = $"{name}  ·  {listing.Release.Version}",
                            Summary = mismatch ? $"Vintage Story {inventory.Game}\n{tags}"
                                : $"{listing.BlockReason}  ·  ModDB release {releaseId}\n{tags}",
                            DetailsLabel = "Release notes",
                            Details = listing.Release.Changelog ?? ""
                        };
                        return new($"{unavailable.Context}\n{unavailable.Summary}\n{unavailable.Details}",
                            Presentation: unavailable);
                    }
                    var explanation = $"No newer stable release lists Vintage Story {inventory.Game}."
                        + (advisory is null ? "" : $"\nVersion {advisory} targets an earlier game patch.");
                    return new($"{name} {local?.Version}. {explanation}", Presentation: new UpdatePresentation
                    {
                        Heading = "No compatible update",
                        Context = $"{name}  ·  {local?.Version}",
                        Summary = explanation
                    });
                }
                var release = (selected ?? downgrade)!;
                var kind = local is null ? "install" : downgrade is null ? "update" : "downgrade";
                var change = local is null ? $"{name} {release.Version}" : $"{name} {local.Version} → {release.Version}";
                var presentation = new UpdatePresentation
                {
                    Heading = kind switch { "install" => "Available to install", "downgrade" => "Older release", _ => "Update available" },
                    Context = change,
                    Summary = $"Vintage Story {release.Tag}  ·  ModDB release {release.Id}  ·  ZIP not checked",
                    DetailsLabel = "Release notes",
                    Details = release.Changelog ?? ""
                };
                var summary = $"{change} (release {release.Id})\nGame tag: {release.Tag}\n{release.Changelog}";
                try
                {
                    await modDb.Resolve(id, release, cancel);
                    if (local is null) CheckAbsent(inventory, id);
                    else CheckOriginal(inventory, local);
                }
                catch (InvalidOperationException invalid)
                {
                    presentation.Heading = "Update blocked";
                    presentation.Summary += $"\n{invalid.Message}";
                    return new($"{summary}\n\nBlocked: {invalid.Message}", Presentation: presentation);
                }
                if (kind == "downgrade")
                    presentation.Summary += "\nOlder versions may not read newer save data.";
                return new($"{summary}\n\nBASIC Mod Manager checks ZIP metadata and dependencies after download.",
                    kind == "downgrade" ? [] : [kind == "install" ? "install" : "download"], release.Id, Presentation: presentation,
                    ReviewedTarget: new ChangeTarget { ModId = id, ReleaseId = release.Id, Kind = kind, Label = change, Version = release.Version });
            }
            var journal = new TrialJournal(directory, inventory.InRoots);
            var trial = journal.Read();
            var sets = new ModSetJournal(directory, inventory.Roots);
            var set = sets.Read();
            if (inventory.InRoots(directory))
                return new($"The BASIC Mod Manager state directory is inside a mod search path. Check {directory}");
            var singlePending = trial is not null && !Closed(trial);
            var setPending = set is not null && !ModSetJournal.IsTerminal(set);
            if (singlePending && setPending)
                return new("Two updates are unfinished. Review both saved records before changing files.");
            if (action is "disable" or "enable")
                return await Switch(inventory, request, Pending(trial, set), AwaitingRestart(trial, set), editor);
            if (action == "plan")
                return singlePending || setPending
                    ? new("Finish the pending changes before verifying more mods.")
                    : await BuildSet(inventory, sets, request.Targets, mayMutate, cancel);
            if (action is "download" or "install")
            {
                if (setPending) return new("Finish the pending changes before downloading another mod.");
            }
            else if (UseSet(directory, set, trial))
                return await ExecuteSet(inventory, sets, set!, action, trialId, mayMutate, cancel);

            if (trial is not null && !journal.HasExpectedRoots(trial)
                && (inventory.InRoots(directory) || trial.Phase is not
                    (TrialPhase.Cancelled or TrialPhase.Restored or TrialPhase.RecoveryClosed)))
                return new UpdaterResult($"The saved file locations no longer match the mod search paths. Check the recorded paths before changing files."
                    + $"\nOriginal: {trial.OriginalPath}\nNew ZIP: {trial.CandidatePath}"
                    + $"\nUpdate folder: {journal.TrialDirectory(trial.Id)}\nSearch paths: {string.Join(", ", inventory.Roots)}",
                    TrialId: trial.Id);
            if (action is "download" or "install")
            {
                if (trial is not null && trial.Phase is not (TrialPhase.Accepted or TrialPhase.Cancelled or TrialPhase.Restored or TrialPhase.RecoveryClosed))
                    return new("Finish the pending changes before downloading another mod.");
                var local = action == "install" ? null : inventory.Find(id)
                    ?? throw new InvalidOperationException("The enabled mod is absent or has an ambiguous loaded source.");
                var root = local is null ? CheckAbsent(inventory, id) : Path.GetDirectoryName(local.Path)!;
                if (local is not null) CheckOriginal(inventory, local);
                var release = await Select(inventory, id, local?.Version, releaseId, cancel);
                var uri = await modDb.Resolve(id, release, cancel);
                if (!await mayMutate()) return new(inventory.Denied);
                var newId = Guid.NewGuid();
                var work = journal.TrialDirectory(newId);
                Paths.RequireUnlinked(work);
                Directory.CreateDirectory(work);
                Paths.SyncDirectory(Path.GetDirectoryName(directory)!);
                Paths.SyncDirectory(directory);
                var partial = Path.Combine(work, "download.part");
                var staged = Path.Combine(work, "candidate.zip");
                string hash;
                try
                {
                    await modDb.Download(uri, partial, cancel);
                    var candidate = Archive.Verify(partial);
                    cancel.ThrowIfCancellationRequested();
                    hash = Archive.Hash(partial);
                    var blocked = CheckPackage(inventory, new(id, release.Version, release.Id, hash, candidate), local is null);
                    if (blocked is not null) return blocked;
                    if (!await mayMutate()) return new(inventory.Denied);
                    if (local is null) CheckAbsent(inventory, id);
                    else CheckOriginal(inventory, local);
                    File.Move(partial, staged);
                }
                finally
                {
                    File.Delete(partial);
                    if (!Directory.EnumerateFileSystemEntries(work).Any())
                        Directory.Delete(work);
                }
                Paths.SyncDirectory(work);
                trial = new Trial(newId, id, local?.Version ?? "", release.Version, release.Id,
                    local?.Path ?? TrialJournal.InstallOriginalPath(root, newId), local is null ? "" : Archive.Hash(local.Path),
                    TrialJournal.UpdatePath(root, newId), hash, TrialPhase.Verified, boot, local is null, release.FileId);
                journal.Begin(trial);
                return Status(inventory, journal, trial);
            }
            if (trial is null) return new("No pending update.");
            if (action == "status") return Status(inventory, journal, trial);
            if (action == "observe")
            {
                if (!Paths.CanMove) return Status(inventory, journal, trial);
                trial = journal.Reconcile(trial, boot);
                if (trial.Phase is TrialPhase.Armed or TrialPhase.Accepted or TrialPhase.RollbackAwaitingRestart
                    && trial.Boot != boot && OriginalLoaded(inventory, trial)
                    && !Paths.Exists(trial.CandidatePath) && journal.OriginalRestored(trial))
                    trial = journal.Transition(trial, TrialPhase.Restored, boot);
                return Status(inventory, journal, trial);
            }
            if (trial.Id != trialId) return new("The pending changes were updated. Refresh update status.");
            if (action == "recheck")
            {
                await RecheckRelease(inventory, trial, cancel);
                if (CheckTrialFiles(inventory, journal, trial) is { } blocked) return blocked;
                return Status(inventory, journal, trial) with { Text = "ZIP verified again.\n" + Status(inventory, journal, trial).Text };
            }
            if (action == "close-recovery" && trial.Phase == TrialPhase.RollbackAwaitingRestart
                && trial.Boot != boot && inventory.Ready)
            {
                if (!await mayMutate()) return new(inventory.Denied);
                journal.OriginalRestored(trial);
                trial = journal.Transition(trial, TrialPhase.RecoveryClosed, boot);
                return Status(inventory, journal, trial);
            }
            if (action == "discard" && trial.Phase == TrialPhase.Verified)
            {
                if (!await mayMutate()) return new(inventory.Denied);
                trial = journal.DiscardDownload(trial, boot);
                return Status(inventory, journal, trial);
            }
            if (!Paths.CanMove)
                return new("Moving verified ZIPs requires Windows or Linux.");
            if (action == "arm" && trial.Phase == TrialPhase.Verified)
            {
                await RecheckRelease(inventory, trial, cancel);
                if (!await mayMutate()) return new(inventory.Denied);
                if (CheckTrialFiles(inventory, journal, trial) is { } blocked) return blocked;
                Paths.VerifyMove(journal.TrialDirectory(trial.Id), Path.GetDirectoryName(trial.CandidatePath)!);
                trial = journal.Transition(trial, TrialPhase.Arming, boot);
                return Status(inventory, journal, trial);
            }
            if (!await mayMutate()) return new(inventory.Denied);
            if (action == "cancel" && trial.Phase == TrialPhase.Armed && trial.Boot == boot)
                trial = journal.Transition(trial, TrialPhase.Cancelling, boot);
            else if (action == "accept" && trial.Phase == TrialPhase.Armed && trial.Boot != boot
                && Matches(inventory, trial.ModId, trial.CandidateVersion, trial.CandidatePath))
                trial = journal.Transition(trial, TrialPhase.Accepting, boot);
            else if (action == "rollback" && trial.Phase is TrialPhase.Armed or TrialPhase.Accepted)
                trial = journal.Transition(trial, TrialPhase.RollingBack, boot);
            else if (action == "resume" && trial.Phase is TrialPhase.Arming or TrialPhase.Cancelling
                or TrialPhase.Accepting or TrialPhase.RollingBack)
                trial = journal.Reconcile(trial, boot);
            else
                return new("That action is no longer available. Refresh update status.");
            return Status(inventory, journal, trial);
        }
        finally
        {
            mutex.Release();
        }
    }

    private async Task<Release> Select(Inventory inventory, string id, string? original, int releaseId, CancellationToken cancel)
    {
        var (options, _, _) = await modDb.Releases(id, original, inventory.Game, cancel, inventory.Target);
        return options.SingleOrDefault(release => release.Id == releaseId)
            ?? throw new InvalidOperationException("The reviewed release is no longer eligible. Review again.");
    }

    private async Task RecheckRelease(Inventory inventory, Trial trial, CancellationToken cancel)
    {
        if (trial.Phase is not (TrialPhase.Verified or TrialPhase.Armed))
            throw new InvalidOperationException($"You can verify the download again until the {inventory.Machine} restarts.");
        var release = await Select(inventory, trial.ModId, trial.IsInstall ? null : trial.OriginalVersion, trial.ReleaseId, cancel);
        if (release.Version != trial.CandidateVersion || trial.FileId > 0 && trial.FileId != release.FileId)
            throw new InvalidOperationException("ModDB changed the exact approved release or file. Review it again.");
        await modDb.Resolve(trial.ModId, release, cancel);
    }

    private static UpdaterResult? CheckTrialFiles(Inventory inventory, TrialJournal journal, Trial trial)
    {
        var candidate = trial.Phase == TrialPhase.Verified ? journal.Staged(trial) : trial.CandidatePath;
        TrialJournal.Expect(candidate, trial.CandidateHash);
        journal.ExpectOriginal(trial);
        if (trial.IsInstall)
        {
            CheckAbsent(inventory, trial.ModId, trial.Phase == TrialPhase.Armed ? trial.CandidatePath : null);
        }
        else
        {
            var local = inventory.Find(trial.ModId) ?? throw new InvalidOperationException("The mod is absent from the enabled inventory.");
            CheckOriginal(inventory, local, trial);
        }
        return CheckPackage(inventory, new(trial.ModId, trial.CandidateVersion, trial.ReleaseId,
            trial.CandidateHash, Archive.Verify(candidate)), trial.IsInstall);
    }

    private static void CheckOriginal(Inventory inventory, Installed local, Trial? trial = null)
    {
        CheckPermittedMod(inventory, local.Id);
        var original = trial?.OriginalPath ?? local.Path;
        if (!original.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            || !inventory.Roots.Contains(Path.GetDirectoryName(original)!, Paths.Comparer))
            throw new InvalidOperationException("Only an existing ZIP in a resolved mod search root can be updated.");
        Paths.RequireUnlinked(original);
        ScanForDuplicates(inventory, local.Id, original, trial?.Phase == TrialPhase.Armed ? trial.CandidatePath : null);
        if (!File.Exists(original)) throw new InvalidOperationException("The original ZIP is missing.");
        var metadataAtOriginal = ReadArchiveMetadata(original);
        if (metadataAtOriginal.Id != local.Id || metadataAtOriginal.Version != (trial?.OriginalVersion ?? local.Version))
            throw new InvalidOperationException("The original ZIP differs from the loaded version.");
    }

    private static void ScanForDuplicates(Inventory inventory, string modId, string? original, string? candidate)
    {
        var known = inventory.Mods.Select(mod => mod.Path).ToHashSet(Paths.Comparer);
        foreach (var root in inventory.Roots.Where(Directory.Exists))
        {
            Paths.RequireUnlinked(root);
            foreach (var entry in Directory.EnumerateFileSystemEntries(root))
            {
                if (Paths.Comparer.Equals(entry, original) || Paths.Comparer.Equals(entry, candidate)) continue;
                var extension = Path.GetExtension(entry).ToLowerInvariant();
                var folder = Directory.Exists(entry);
                if (!folder && extension is not (".zip" or ".cs" or ".dll")) continue;
                Paths.RequireUnlinked(entry);
                if (known.Contains(entry) && extension != ".zip" && !folder) continue;
                string? id;
                if (folder)
                {
                    var metadata = Path.Combine(entry, "modinfo.json");
                    Paths.RequireUnlinked(metadata);
                    if (!File.Exists(metadata) && !Directory.EnumerateFiles(entry, "*", SearchOption.TopDirectoryOnly)
                        .Any(file => Path.GetExtension(file).ToLowerInvariant() is ".dll" or ".cs"))
                        continue;
                    if (!File.Exists(metadata))
                        throw new InvalidOperationException($"Mod folder ID could not be established: {entry}");
                    id = InspectMetadata(metadata, () =>
                    {
                        using var stream = File.OpenRead(metadata);
                        if (stream.Length > 262144) throw new InvalidDataException("modinfo.json exceeds the size limit.");
                        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions
                        {
                            CommentHandling = JsonCommentHandling.Skip,
                            AllowTrailingCommas = true
                        });
                        return doc.RootElement.EnumerateObject().Single(property =>
                            property.Name.Equals("modid", StringComparison.OrdinalIgnoreCase)).Value.GetString()
                            ?? throw new InvalidDataException("Missing folder mod ID.");
                    });
                }
                else if (extension == ".zip")
                {
                    id = ReadArchiveMetadata(entry).Id;
                }
                else
                    throw new InvalidOperationException($"Loose mod ID could not be established: {entry}");
                if (string.Equals(id, modId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Another copy already uses the mod ID: {entry}");
            }
        }
    }

    internal static Package ReadArchiveMetadata(string path) => InspectMetadata(path, () =>
    {
        using var zip = ZipFile.OpenRead(path);
        return Archive.ReadMetadata(zip);
    });

    private static T InspectMetadata<T>(string path, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException($"Could not read mod metadata in {path}. {error.Message}", error);
        }
    }

    internal static UpdaterResult? CheckPackage(Inventory inventory, VerifiedCandidate candidate, bool install)
    {
        var plan = UpdatePlanner.Validate(inventory, [candidate]);
        if (!plan.Accepted) return Compatibility.Blocked(inventory, plan);
        if (install) CheckInstalledProviders(inventory, candidate.Manifest);
        return null;
    }

    internal static bool Satisfies(string? installed, string requirement) => installed is not null
        && (requirement is "" or "*" || SemVer.TryParse(installed, out var provided)
            && SemVer.TryParse(requirement, out var requested) && provided.CompareTo(requested) >= 0);

    internal UpdaterResult Status(Inventory inventory, TrialJournal journal, Trial trial)
    {
        var original = trial.IsInstall ? "Not installed" : trial.OriginalVersion;
        var direction = trial.Phase is TrialPhase.RollingBack or TrialPhase.Cancelling or TrialPhase.RollbackAwaitingRestart or TrialPhase.Restored
            ? $"{trial.CandidateVersion} → {original}" : $"{original} → {trial.CandidateVersion}";
        var title = $"{trial.ModId} {direction}";
        var candidateLoaded = trial.Boot != boot
            && Matches(inventory, trial.ModId, trial.CandidateVersion, trial.CandidatePath);
        var (heading, state, actions) = trial.Phase switch
        {
            TrialPhase.Verified => ("Download verified", "ZIP and dependency checks passed. The download is outside Mods.", new[] { "arm", "recheck", "discard" }),
            TrialPhase.Armed when trial.Boot == boot => ("Ready for next restart", inventory.Local ? "Restart Vintage Story and enter a world to load this ZIP." : "The new ZIP is in Mods. The previous files are still running until the server restarts.", ["recheck", "cancel"]),
            TrialPhase.Armed when candidateLoaded => ("New version loaded", "The selected ZIP loaded and the world started.", ["accept", "rollback"]),
            TrialPhase.Armed => ("Couldn’t confirm the new version", $"The {inventory.Machine} did not confirm that the expected ZIP loaded. Check the {inventory.Machine} log.", ["rollback"]),
            TrialPhase.Accepted => ("Update kept", "Rollback is available until the next download is verified.", ["rollback"]),
            TrialPhase.RollbackAwaitingRestart when trial.Boot != boot && inventory.Ready =>
                ("Original startup unconfirmed", "Check the startup log to see whether the original version loaded before closing recovery.", ["close-recovery"]),
            TrialPhase.RollbackAwaitingRestart => ("Restart to finish rollback", "The previous files are back in Mods. Startup is still unconfirmed.", Array.Empty<string>()),
            TrialPhase.Restored => ("Original version restored", "The previous version loaded after rollback.", []),
            TrialPhase.Cancelled => ("Changes cancelled", "The current mods remain in place. No restart is needed.", []),
            TrialPhase.RecoveryClosed => ("Recovery closed", "The previous files are in place. Check the startup log.", []),
            TrialPhase.Arming => ("Recovery action needed", "Loading the new ZIP was interrupted. Resume recovery to move it back out of Mods, then download and verify it again.", ["resume"]),
            _ => ("Recovery action needed", $"File operation pending ({trial.Phase}). Inspect pending.json and file hashes if resume fails.", ["resume"])
        };
        if (!Paths.CanMove && trial.Phase == TrialPhase.Verified)
        {
            state = "The ZIP is verified outside Mods. Loading it on restart requires Windows or Linux.";
            actions = ["recheck", "discard"];
        }
        if (trial.Phase == TrialPhase.Armed && candidateLoaded && !trial.IsInstall)
            state = $"The expected ZIP loaded and the world started. A duplicate ID warning for {trial.ModId} is expected while both versions are in Mods.";
        if (trial.IsInstall)
        {
            if (trial.Phase == TrialPhase.Accepted) (heading, state) = ("Install kept", "Removal by rollback is available until the next download is verified.");
            if (trial.Phase == TrialPhase.Restored) (heading, state) = ("Install removed", "The world started without the new mod.");
            if (trial.Phase == TrialPhase.RollbackAwaitingRestart && actions.Length == 0)
                state = "The new ZIP is outside Mods. Removal is still unconfirmed.";
        }
        if (trial.Phase == TrialPhase.Accepted && inventory.Ready
            && !Matches(inventory, trial.ModId, trial.CandidateVersion, trial.CandidatePath))
            state = $"This is the last kept version. The {inventory.Machine} couldn’t confirm that this ZIP is running now. Check Installed and the startup log before rolling back.";
        var name = inventory.Mods.FirstOrDefault(mod => mod.Id == trial.ModId)?.Name ?? trial.ModId;
        var rollbackChanges = $"{name}  ·  {trial.CandidateVersion} → {original}";
        var restoring = trial.Phase is TrialPhase.RollingBack or TrialPhase.Cancelling or TrialPhase.RollbackAwaitingRestart;
        (string, string?, string?)[] restores = [(trial.ModId, trial.CandidateVersion, trial.IsInstall ? null : trial.OriginalVersion)];
        var reenabled = trial.Phase is TrialPhase.Restored or TrialPhase.RecoveryClosed ? ""
            : OperatorView.RestoredWhileDisabled(inventory.Disabled, restores, restoring: true);
        if ((restoring || actions.Contains("rollback") || actions.Contains("cancel"))
            && OperatorView.RestoredWhileDisabled(inventory.Disabled, restores, restoring) is { Length: > 0 } warning)
            state += $" {warning}";
        var presentation = new UpdatePresentation
        {
            Heading = heading,
            Context = trial.Phase switch
            {
                TrialPhase.Restored or TrialPhase.Cancelled or TrialPhase.RecoveryClosed => $"{name}  ·  {original}",
                TrialPhase.RollbackAwaitingRestart or TrialPhase.RollingBack or TrialPhase.Cancelling => rollbackChanges,
                TrialPhase.Accepted => $"{name}  ·  {trial.CandidateVersion}",
                _ => $"{name}  ·  {original} → {trial.CandidateVersion}"
            },
            RollbackChanges = rollbackChanges + (reenabled.Length == 0 ? "" : $"\n\n{reenabled}"),
            Summary = state
        };
        if (trial.Phase is TrialPhase.Cancelled or TrialPhase.Restored or TrialPhase.RecoveryClosed)
        {
            presentation.DetailsLabel = "Update folder";
            presentation.Details = journal.TrialDirectory(trial.Id);
            var outcome = trial.Phase == TrialPhase.Restored ? title : $"{trial.ModId} {original}";
            return new UpdaterResult($"{heading}  ·  {outcome}\n{state}\nAny retained files are in {presentation.Details}.",
                actions, trial.ReleaseId, trial.Id, Presentation: presentation, TrialState: trial.Phase.ToString());
        }
        if (trial.Phase == TrialPhase.RollbackAwaitingRestart)
            return new UpdaterResult($"{heading}\n{rollbackChanges}\n{state}", actions, trial.ReleaseId, trial.Id, Presentation: presentation, TrialSummary: $"{heading}  ·  {name}", TrialState: trial.Phase.ToString());

        var last = trial.IsInstall ? 3 : 4;
        var recovery = "\n\nKeep a restorable backup of your world, configs and mod data."
            + (inventory.Local ? "\n\n1. Exit Vintage Story completely." : "\n\n1. Stop the server and pause automatic restarts.")
            + $" Compare the paths and hashes in {Path.Combine(inventory.StatePath, "pending.json")}. Never overwrite an existing file."
            + (trial.IsInstall ? "" : $"\n\n2. If the original was archived, move it from\n{journal.Archived(trial)}\nback to\n{trial.OriginalPath}")
            + $"\n\n{last - 1}. If the new ZIP is still in Mods, move it from\n{trial.CandidatePath}\nto\n{journal.Staged(trial)}"
            + $"\n\n{last}. If both locations are occupied or a file has changed, keep the {inventory.Machine} stopped and check its hash."
            + $"\n\n{last + 1}. Restore the backup if the mods changed saved data. Then start the {inventory.Machine} and check its log.";
        presentation.DetailsLabel = "Host recovery";
        presentation.Details = recovery.TrimStart();
        return new UpdaterResult($"{title}\n{state}{recovery}", actions, trial.ReleaseId, trial.Id, Presentation: presentation,
            TrialSummary: Closed(trial) ? "" : $"{heading}  ·  {name}  {direction}",
            RecoveryInstructions: recovery.TrimStart(), TrialState: trial.Phase.ToString());
    }

    internal static bool Matches(Inventory inventory, string id, string version, string path)
    {
        var mod = inventory.Find(id);
        return inventory.Ready && mod is { Ready: true } && mod.Version == version && Paths.Comparer.Equals(mod.Path, path);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        modDb.Dispose();
    }
}
