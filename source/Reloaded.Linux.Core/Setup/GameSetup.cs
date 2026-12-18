using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.Saves;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Core.Setup;

/// <summary>A problem that stops setup; shown to the user as is.</summary>
public sealed class SetupBlockedException(string message) : Exception(message);

/// <summary>A conflicting file found in the game folder, with the fix the profile prescribes.</summary>
/// <param name="FullPath">The file on disk (real spelling).</param>
/// <param name="Conflict">The profile entry.</param>
public sealed record FoundConflict(string FullPath, ConflictFile Conflict);

/// <summary>Everything decided before setup changes anything. Built by <see cref="GameSetup.Prepare"/>.</summary>
public sealed record SetupPlan
{
    /// <summary>The exe and its identity.</summary>
    public required ExeIdentity Identity { get; init; }

    /// <summary>Name for the Steam library.</summary>
    public required string Name { get; init; }

    /// <summary>Game profile, if any.</summary>
    public GameProfile? Profile { get; init; }

    /// <summary>Usable proxy names, best first (never empty).</summary>
    public required IReadOnlyList<string> ProxyCandidates { get; init; }

    /// <summary>Steam account to use.</summary>
    public required SteamAccount Account { get; init; }

    /// <summary>Existing shortcut to adopt (sh-pc-installer's, or an existing entry for the same exe), if any.</summary>
    public uint? AdoptAppId { get; init; }

    /// <summary>Installed compatibility tools, suggested first.</summary>
    public required IReadOnlyList<string> CompatToolChoices { get; init; }

    /// <summary>Conflicting files the user should fix (they don't block setup).</summary>
    public required IReadOnlyList<FoundConflict> Conflicts { get; init; }

    /// <summary>Non-blocking warnings (unrecognised exe, …).</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>The Steam app id setup will use.</summary>
    public uint SteamAppId => AdoptAppId ?? new Shortcut(Name, Identity.ExePath, Path.GetDirectoryName(Identity.ExePath)!).AppId;
}

/// <summary>
/// Sets up one non-Steam game for modding, in resumable stages (see the plan's §2 step 3):
/// <list type="number">
/// <item><see cref="Prepare"/>: checks only, changes nothing.</item>
/// <item><see cref="AddToSteamAsync"/>: shortcut (or adopt), compat tool, default files; Steam restarted.</item>
/// <item><see cref="WaitForPrefixAsync"/>: the user presses Play once; Steam/Proton build the prefix.</item>
/// <item><see cref="InstallLoaderAsync"/>: .NET, Reloaded, ASI loader, ReloadedII.json, AppConfig.json.</item>
/// <item><see cref="EnableAsync"/>: launch options load our proxy; Steam restarted.</item>
/// </list>
/// Each stage records itself in <see cref="GameRegistry"/> only after its work is on disk.
/// </summary>
public sealed class GameSetup
{
    private readonly SteamInstall _steam;
    private readonly ISteamControl _control;
    private readonly HostLayout _layout;
    private readonly ProfileStore _profiles;
    private readonly GameRegistry _registry;

    /// <summary>Creates a setup runner.</summary>
    public GameSetup(SteamInstall steam, ISteamControl control, HostLayout layout, ProfileStore profiles, GameRegistry registry)
    {
        _steam = steam;
        _control = control;
        _layout = layout;
        _profiles = profiles;
        _registry = registry;
    }

    /// <summary>
    /// Checks the exe and the Steam side and decides what setup will do. Changes nothing.
    /// </summary>
    /// <param name="identity">From <see cref="ExeIdentifier.IdentifyAsync"/>.</param>
    /// <param name="name">Library name; usually the index's <c>AppName</c>, else the exe's name.</param>
    /// <param name="account">A specific Steam account, or null for the most recent.</param>
    /// <exception cref="SetupBlockedException">SafeDisc, unsupported exe, missing data folders, no usable proxy.</exception>
    /// <exception cref="AccountChoiceException">The Steam account must be chosen by the user.</exception>
    public SetupPlan Prepare(ExeIdentity identity, string name, uint? account = null)
    {
        if (identity.Pe.SafeDiscProtected)
            throw new SetupBlockedException(
                $"{Path.GetFileName(identity.ExePath)} is protected by SafeDisc, which Proton can't run. " +
                "Choose an unprotected copy of the game's exe that you already own.");
        if (identity.Pe.Architecture is not (PeArchitecture.X86 or PeArchitecture.X64))
            throw new SetupBlockedException($"{Path.GetFileName(identity.ExePath)} isn't a 32-bit or 64-bit Windows game.");

        var profile = _profiles.Find(identity.AppId);
        var gameDir = Path.GetDirectoryName(identity.ExePath)!;
        foreach (var required in profile?.RequiredRelativeDirs ?? [])
            if (FindCaseInsensitive(gameDir, required, directory: true) == null)
                throw new SetupBlockedException($"The game folder has no \"{required}\" folder next to the exe. Is the install complete?");

        var proxies = ProxySelector.Candidates(identity.Imports, identity.Pe.Architecture, profile?.PreferredProxy, profile?.AvoidProxies);
        if (proxies.Count == 0)
            throw new SetupBlockedException($"{Path.GetFileName(identity.ExePath)} loads none of the DLLs Reloaded's ASI loader can use under Proton.");

        var steamAccount = _steam.ChooseAccount(account);

        // Adopt rather than duplicate: sh-pc-installer's recorded shortcut first, else an existing entry for this exe.
        uint? adopt = null;
        var manifest = ShinstallManifest.TryLoad(gameDir)?.SteamShortcut;
        var shortcuts = _steam.ListShortcuts(steamAccount.Id);
        if (manifest != null && manifest.Account == steamAccount.Id && shortcuts.Any(s => s.AppId == manifest.AppId))
            adopt = manifest.AppId;
        else
            adopt = shortcuts.FirstOrDefault(s => s.ExeField.Trim('"') == identity.ExePath)?.AppId;

        var warnings = new List<string>();
        if (!identity.Recognised)
            warnings.Add(identity.IndexMatches.Count > 0
                ? "This exe's version isn't the one Reloaded's community lists for this game; some mods may not work."
                : "This game isn't in Reloaded's community index; mods aren't listed for it and the exe is unverified.");

        var conflicts = (profile?.ConflictFiles ?? [])
            .Select(c => (Conflict: c, Path: FindCaseInsensitive(gameDir, c.Path, directory: false)))
            .Where(c => c.Path != null)
            .Select(c => new FoundConflict(c.Path!, c.Conflict))
            .ToList();

        return new SetupPlan
        {
            Identity = identity,
            Name = name,
            Profile = profile,
            ProxyCandidates = proxies,
            Account = steamAccount,
            AdoptAppId = adopt,
            CompatToolChoices = _steam.CompatTools().Choices(),
            Conflicts = conflicts,
            Warnings = warnings,
        };
    }

    /// <summary>Applies a conflict's fix (rename to <c>.disabled</c>, or move to the app's backup folder).</summary>
    public string FixConflict(FoundConflict found)
    {
        var target = found.Conflict.Action switch
        {
            ConflictAction.Disable => found.FullPath + ".disabled",
            _ => Path.Combine(_layout.DataRoot, "Backup", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"), Path.GetFileName(found.FullPath)),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(found.FullPath, target, overwrite: false);
        return target;
    }

    /// <summary>
    /// Stage 1: adds the shortcut (or adopts the existing one) mapped to <paramref name="compatTool"/>, writes the
    /// profile's default files (e.g. Heroes' <c>sonic_h.ini</c>) into the prefix folder before the first launch,
    /// and restarts Steam if it was running. Launch options stay empty until <see cref="EnableAsync"/>.
    /// </summary>
    public async Task<GameRecord> AddToSteamAsync(SetupPlan plan, string compatTool, CancellationToken token = default)
    {
        var wasRunning = await _control.CloseAsync(token);
        try
        {
            uint appId;
            if (plan.AdoptAppId is { } adopted)
            {
                appId = adopted;
            }
            else
            {
                var gameDir = Path.GetDirectoryName(plan.Identity.ExePath)!;
                appId = _steam.AddShortcut(plan.Account.Id, new Shortcut(plan.Name, plan.Identity.ExePath, gameDir), compatTool);
            }

            if (plan.Profile != null)
                DefaultFiles.WriteIfMissing(plan.Profile, _profiles, _steam.AppDataDir(appId));

            var record = new GameRecord
            {
                AppId = plan.Identity.AppId,
                Name = plan.Name,
                ExePath = plan.Identity.ExePath,
                SteamAppId = appId,
                Account = plan.Account.Id,
                Architecture = plan.Identity.Pe.Architecture,
                Proxy = plan.ProxyCandidates[0],
                CompatTool = plan.AdoptAppId == null ? compatTool : null,
                Adopted = plan.AdoptAppId != null,
                LaunchOptionsExtra = plan.Profile?.LaunchOptionsExtra,
                Stage = _steam.PrefixReady(appId) ? SetupStage.PrefixReady : SetupStage.ShortcutAdded,
            };
            _registry.Upsert(record);
            return record;
        }
        finally
        {
            if (wasRunning)
                _control.Start();
        }
    }

    /// <summary>
    /// Stage 2: waits until Proton has built the prefix (the user pressed Play once and quit). Returns at once if it
    /// already exists, e.g. for an adopted install that has been played.
    /// </summary>
    public async Task<GameRecord> WaitForPrefixAsync(GameRecord record, TimeSpan pollInterval, CancellationToken token)
    {
        while (!_steam.PrefixReady(record.SteamAppId))
            await Task.Delay(pollInterval, token);

        if (record.Stage >= SetupStage.PrefixReady)
            return record;
        var updated = record with { Stage = SetupStage.PrefixReady };
        _registry.Upsert(updated);
        return updated;
    }

    /// <summary>
    /// Stage 3: installs the shared Reloaded release (once), .NET into this prefix (if missing), deploys the ASI
    /// loader, and writes <c>ReloadedII.json</c> and <c>AppConfig.json</c>. Safe to re-run (Repair).
    /// </summary>
    public async Task<GameRecord> InstallLoaderAsync(GameRecord record, HttpClient http, LoaderRelease release,
        string? appArguments = null, IProgress<(string Step, double Progress)>? progress = null, CancellationToken token = default)
    {
        if (!_steam.PrefixReady(record.SteamAppId))
            throw new SetupBlockedException("The game's Proton prefix doesn't exist yet. Start the game once from Steam, then quit it.");

        var pfx = Path.Combine(_steam.PrefixDir(record.SteamAppId), "pfx");

        if (!LoaderInstaller.IsInstalled(_layout, release))
            await LoaderInstaller.InstallAsync(http, _layout, release, Report(progress, "Reloaded"), token);

        if (!DotNetRuntimeInstaller.IsInstalled(pfx, record.Architecture))
            await DotNetRuntimeInstaller.InstallAsync(http, pfx, record.Architecture,
                Path.Combine(_layout.DataRoot, ".download-dotnet"), Report(progress, ".NET"), token);

        progress?.Report(("ASI loader", 0));
        AsiDeployer.Deploy(record.ExePath, record.Architecture, record.Proxy, _layout);
        LoaderConfigWriter.Write(_steam.AppDataDir(record.SteamAppId), _layout);
        AppConfigWriter.Write(_layout, record.AppId, record.Name, record.ExePath, appArguments);
        foreach (var dir in new[] { _layout.ModsDir, _layout.ModUserConfigDir, _layout.MiscConfigDir, _layout.PluginsDir })
            Directory.CreateDirectory(dir);
        progress?.Report(("ASI loader", 1));

        var updated = record with
        {
            AppArguments = string.IsNullOrWhiteSpace(appArguments) ? record.AppArguments : appArguments,
            Stage = record.Stage > SetupStage.LoaderInstalled ? record.Stage : SetupStage.LoaderInstalled,
        };
        _registry.Upsert(updated);
        return updated;
    }

    /// <summary>
    /// Stage 4: sets the shortcut's launch options so Wine loads our proxy (<c>WINEDLLOVERRIDES</c>), with the
    /// profile's extra options and the game's arguments. Closes and restarts Steam around the write.
    /// </summary>
    public async Task<GameRecord> EnableAsync(GameRecord record, CancellationToken token = default)
    {
        if (record.Stage < SetupStage.LoaderInstalled)
            throw new SetupBlockedException("Install the loader before enabling mods.");

        var wasRunning = await _control.CloseAsync(token);
        try
        {
            if (!_steam.SetLaunchOptions(record.Account, record.SteamAppId, LaunchOptionsFor(record)))
                throw new SetupBlockedException($"The Steam shortcut for {record.Name} is gone. Use Repair to add it again.");
            var updated = record with { Stage = SetupStage.Enabled };
            _registry.Upsert(updated);
            return updated;
        }
        finally
        {
            if (wasRunning)
                _control.Start();
        }
    }

    /// <summary>
    /// Turns mod loading off: empty launch options and our proxy/bootstrapper removed from the game folder. The
    /// shortcut, prefix and saves stay. The game then runs exactly as before setup.
    /// </summary>
    public async Task<GameRecord> DisableModLoadingAsync(GameRecord record, CancellationToken token = default)
    {
        var wasRunning = await _control.CloseAsync(token);
        try
        {
            _steam.SetLaunchOptions(record.Account, record.SteamAppId, "");
            AsiDeployer.Remove(record.ExePath, record.Architecture, record.Proxy, _layout);
            var updated = record with { Stage = _steam.PrefixReady(record.SteamAppId) ? SetupStage.PrefixReady : SetupStage.ShortcutAdded };
            _registry.Upsert(updated);
            return updated;
        }
        finally
        {
            if (wasRunning)
                _control.Start();
        }
    }

    /// <summary>
    /// Removes a game from the app. Saves are backed up first (see <see cref="SaveBackup"/>). Then:
    /// an <b>adopted</b> shortcut (e.g. sh-pc-installer's) only loses mod loading and keeps its shortcut, prefix and
    /// saves; a shortcut <b>we added</b> is removed with its prefix, because its stable app id would otherwise reuse
    /// the old prefix next time. Shared mods are never deleted. Returns the save backup folder, if one was made.
    /// </summary>
    public async Task<string?> RemoveGameAsync(GameRecord record, CancellationToken token = default)
    {
        string? backup = null;
        var profile = _profiles.Find(record.AppId);
        if (profile != null)
            backup = SaveBackup.Backup(profile, _profiles, _steam.AppDataDir(record.SteamAppId), _layout.SavesBackupDir, DateTime.UtcNow);

        var wasRunning = await _control.CloseAsync(token);
        try
        {
            AsiDeployer.Remove(record.ExePath, record.Architecture, record.Proxy, _layout);
            RemoveGameFiles(record);
            if (record.Adopted)
            {
                _steam.SetLaunchOptions(record.Account, record.SteamAppId, "");
            }
            else
            {
                _steam.RemoveShortcut(record.Account, record.SteamAppId);
                _steam.RemovePrefix(record.SteamAppId);
            }
            _registry.Remove(record.SteamAppId);
            return backup;
        }
        finally
        {
            if (wasRunning)
                _control.Start();
        }
    }

    /// <summary>
    /// Copies a <see cref="ArchiveKind.GameFiles"/> archive's chosen variant (e.g. IndirectSound's <c>dsound.dll</c> +
    /// <c>dsound.ini</c>) next to the game's exe and makes Wine load its DLLs (<c>WINEDLLOVERRIDES</c>). A file it
    /// replaces is backed up and restored by <see cref="RemoveGameFilesAsync"/>.
    /// <para>
    /// It replaces any earlier install it shares a file with (another DSOAL variant, or IndirectSound before DSOAL):
    /// that one's other files are removed, so none stay behind. When the archive has several variants this game can
    /// load, all of them are kept, for <see cref="SwitchGameFileVariantAsync"/>.
    /// </para>
    /// <para>
    /// If one of the DLLs has our ASI loader's proxy name (Heroes uses <c>dsound</c>), the loader moves to the next
    /// proxy the exe imports (e.g. <c>winmm</c>), since a folder can't hold two <c>dsound.dll</c>s.
    /// </para>
    /// Launch options are rewritten (Steam restarted) when mods are already enabled and they change.
    /// </summary>
    /// <exception cref="SetupBlockedException">The DLL takes the loader's name and the exe imports no other usable one.</exception>
    /// <param name="record">The game.</param>
    /// <param name="archive">A <see cref="ArchiveKind.GameFiles"/> archive.</param>
    /// <param name="imports">The exe's imported DLLs; read from the exe when null.</param>
    /// <param name="token">Cancels the Steam restart wait.</param>
    public async Task<GameRecord> InstallGameFilesAsync(GameRecord record, ModArchive archive, IReadOnlyList<string>? imports = null,
        CancellationToken token = default)
    {
        if (archive.Kind != ArchiveKind.GameFiles)
            throw new InvalidOperationException($"{archive.FileName} doesn't hold game-folder files.");
        if (archive.Variant == null)
            throw new InvalidOperationException($"None of the files in {archive.FileName} are for this game.");

        var id = Guid.NewGuid().ToString("N")[..12];
        var store = GameFileStoreDir(record, id);
        var fitting = archive.Variants.Where(v => v.Fits(record.Architecture)).ToList();
        var kept = new List<string>();
        try
        {
            if (fitting.Count > 1)
            {
                foreach (var variant in fitting)
                {
                    foreach (var file in variant.Files)
                    {
                        var copy = Path.Combine(store, kept.Count.ToString(), file);
                        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                        File.Copy(Path.Combine(variant.Root, file), copy, overwrite: true);
                    }
                    kept.Add(variant.Name);
                }
            }
            var set = new GameFileSet { Id = id, Archive = archive.FileName, Variant = archive.Variant.Name, Variants = kept };
            return await InstallSetAsync(record, set, archive.GameFilesRoot, archive.GameFiles, imports, token);
        }
        catch
        {
            if (Directory.Exists(store))
                Directory.Delete(store, recursive: true);
            throw;
        }
    }

    /// <summary>
    /// Puts another of an installed archive's variants (<see cref="GameFileSet.Variants"/>) in the game folder in place
    /// of the current one, e.g. DSOAL for headphones instead of speakers. Takes effect the next time the game starts.
    /// </summary>
    /// <param name="record">The game.</param>
    /// <param name="setId">The installed set (<see cref="GameFileSet.Id"/>).</param>
    /// <param name="variant">One of its <see cref="GameFileSet.Variants"/>.</param>
    /// <param name="token">Cancels the Steam restart wait, if the launch options change.</param>
    public async Task<GameRecord> SwitchGameFileVariantAsync(GameRecord record, string setId, string variant, CancellationToken token = default)
    {
        var set = record.GameFileSets.FirstOrDefault(s => s.Id == setId && s.Id.Length > 0)
                  ?? throw new InvalidOperationException("Those files aren't in the game folder any more.");
        if (set.Variant == variant)
            return record;
        var index = set.Variants.IndexOf(variant);
        if (index < 0)
            throw new InvalidOperationException($"{set.Archive} has no \"{variant}\".");
        var root = Path.Combine(GameFileStoreDir(record, set.Id), index.ToString());
        if (!Directory.Exists(root))
            throw new InvalidOperationException($"The app's copy of {set.Archive} is gone. Install it again to switch.");
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => ModArchive.Relative(root, f)).Order(StringComparer.Ordinal).ToList();
        return await InstallSetAsync(record, set with { Variant = variant }, root, files, null, token);
    }

    /// <summary>The installs of game files, with a record from before sets were kept read as one unnamed set.</summary>
    public static List<GameFileSet> GameFileSetsOf(GameRecord record) =>
        record.GameFileSets.Count > 0 || record.GameFiles.Count == 0
            ? record.GameFileSets
            : [new GameFileSet { Id = "", Archive = "", Files = record.GameFiles, Dlls = record.DllOverrides }];

    /// <summary>The installs that <paramref name="files"/> would replace: those sharing a file with them.</summary>
    public static List<GameFileSet> ReplacedBy(GameRecord record, IEnumerable<string> files) => ReplacedBy(GameFileSetsOf(record), files);

    private static List<GameFileSet> ReplacedBy(List<GameFileSet> sets, IEnumerable<string> files)
    {
        var names = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        return sets.Where(s => s.Files.Any(names.Contains)).ToList();
    }

    /// <summary>
    /// Copies <paramref name="files"/> (relative to <paramref name="root"/>) and the profile's replacements into the
    /// game folder as <paramref name="set"/>, replacing the installs it shares a file with.
    /// </summary>
    private async Task<GameRecord> InstallSetAsync(GameRecord record, GameFileSet set, string root, IReadOnlyList<string> files,
        IReadOnlyList<string>? imports, CancellationToken token)
    {
        var gameDir = Path.GetDirectoryName(record.ExePath)!;
        var profile = _profiles.Find(record.AppId);
        var replacements = ReplacementsFor(profile, files, set.Variant)
            .ToDictionary(r => r.Path, r => r.Resource, StringComparer.OrdinalIgnoreCase);
        var all = files.Concat(replacements.Keys.Where(k => !files.Contains(k, StringComparer.OrdinalIgnoreCase))).ToList();
        foreach (var file in all)
        {
            var target = Path.GetFullPath(Path.Combine(gameDir, file));
            if (!target.StartsWith(Path.GetFullPath(gameDir) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"\"{file}\" would be copied outside the game folder.");
        }
        var dlls = files
            .Where(f => !f.Contains('/') && Path.GetExtension(f).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant())
            .ToList();

        var proxy = record.Proxy;
        if (dlls.Contains(proxy, StringComparer.OrdinalIgnoreCase))
        {
            imports ??= PeInfo.Read(record.ExePath).Imports;
            proxy = ProxySelector.Candidates(imports, record.Architecture, profile?.PreferredProxy, profile?.AvoidProxies)
                .FirstOrDefault(c => !dlls.Contains(c, StringComparer.OrdinalIgnoreCase))
                ?? throw new SetupBlockedException(
                    $"{set.Archive} replaces {record.Proxy}.dll, which Reloaded's loader uses for this game, and the game loads no other DLL the loader can use instead.");
        }

        // Our loader's DLL goes first, so the new files never meet it (and so it isn't "backed up" as a foreign file).
        var loaderDeployed = record.Stage >= SetupStage.LoaderInstalled;
        if (proxy != record.Proxy && loaderDeployed)
            AsiDeployer.Remove(record.ExePath, record.Architecture, record.Proxy, _layout);

        // What this replaces: files the new set doesn't have go (with what they replaced put back); the rest are ours
        // already, and their backups stay.
        var sets = GameFileSetsOf(record);
        var replaced = ReplacedBy(sets, all).Concat(sets.Where(s => s.Id == set.Id && s.Id.Length > 0))
            .Distinct(ReferenceEqualityComparer.Instance).Cast<GameFileSet>().ToList();
        var ours = new HashSet<string>(replaced.SelectMany(s => s.Files), StringComparer.OrdinalIgnoreCase);
        RemoveFiles(record, ours.Where(f => !all.Contains(f, StringComparer.OrdinalIgnoreCase)));

        var backupDir = GameFileBackupDir(record);
        foreach (var file in all)
        {
            var target = FindCaseInsensitive(gameDir, file, directory: false) ?? Path.Combine(gameDir, file);
            if (File.Exists(target) && !ours.Contains(file))
            {
                var backup = Path.Combine(backupDir, file);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(target, backup, overwrite: false);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // Written beside and moved over the old file: a running game keeps the DLL it loaded, intact.
            var temp = target + ".rl-partial";
            if (replacements.TryGetValue(file, out var resource))
                File.WriteAllBytes(temp, _profiles.ReadResource(resource));
            else
                File.Copy(Path.Combine(root, file), temp, overwrite: true);
            File.Move(temp, target, overwrite: true);
        }

        foreach (var old in replaced.Where(s => s.Id != set.Id && s.Id.Length > 0))
            DeleteStore(record, old.Id);

        var newSets = sets.Where(s => !replaced.Any(r => ReferenceEquals(r, s))).Append(set with { Files = all, Dlls = dlls }).ToList();
        var updated = record with
        {
            Proxy = proxy,
            GameFileSets = newSets,
            GameFiles = newSets.SelectMany(s => s.Files).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            DllOverrides = newSets.SelectMany(s => s.Dlls).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        };
        if (proxy != record.Proxy && loaderDeployed)
            AsiDeployer.Deploy(updated.ExePath, updated.Architecture, updated.Proxy, _layout);
        _registry.Upsert(updated);

        return updated.Stage == SetupStage.Enabled && LaunchOptionsFor(updated) != LaunchOptionsFor(record)
            ? await EnableAsync(updated, token)
            : updated;
    }

    /// <summary>The profile's files that replace or join the archive's chosen variant (see <see cref="GameFileReplacement"/>).</summary>
    public static List<GameFileReplacement> ReplacementsFor(GameProfile? profile, ModArchive archive) =>
        ReplacementsFor(profile, archive.GameFiles, archive.Variant?.Name ?? "");

    /// <summary>The profile's files that replace or join a variant's <paramref name="files"/>.</summary>
    public static List<GameFileReplacement> ReplacementsFor(GameProfile? profile, IReadOnlyCollection<string> files, string variant) =>
        (profile?.GameFileReplacements ?? [])
            .Where(r => files.Contains(r.WhenFile, StringComparer.OrdinalIgnoreCase) &&
                        (r.VariantContains == null || variant.Contains(r.VariantContains, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    /// <summary>
    /// Deletes the files <see cref="InstallGameFilesAsync"/> copied, restores what they replaced, and drops their DLL
    /// overrides (rewriting launch options when mods are enabled). The loader keeps its current proxy.
    /// </summary>
    public async Task<GameRecord> RemoveGameFilesAsync(GameRecord record, CancellationToken token = default)
    {
        RemoveGameFiles(record);
        var updated = record with { GameFiles = [], DllOverrides = [], GameFileSets = [] };
        _registry.Upsert(updated);
        return updated.Stage == SetupStage.Enabled ? await EnableAsync(updated, token) : updated;
    }

    private void RemoveGameFiles(GameRecord record)
    {
        RemoveFiles(record, record.GameFiles);
        var backupDir = GameFileBackupDir(record);
        if (Directory.Exists(backupDir))
            Directory.Delete(backupDir, recursive: true);
        var stores = Path.Combine(_layout.DataRoot, "GameFiles", record.SteamAppId.ToString());
        if (Directory.Exists(stores))
            Directory.Delete(stores, recursive: true);
    }

    /// <summary>Deletes our <paramref name="files"/> from the game folder and puts back what each replaced.</summary>
    private void RemoveFiles(GameRecord record, IEnumerable<string> files)
    {
        var gameDir = Path.GetDirectoryName(record.ExePath)!;
        var backupDir = GameFileBackupDir(record);
        foreach (var file in files)
        {
            var target = FindCaseInsensitive(gameDir, file, directory: false);
            // Never delete the loader's own DLL if it took this name since.
            if (target != null && !Path.GetFileNameWithoutExtension(target).Equals(record.Proxy, StringComparison.OrdinalIgnoreCase))
                File.Delete(target);
            var backup = Path.Combine(backupDir, file);
            if (File.Exists(backup))
                File.Move(backup, target ?? Path.Combine(gameDir, file), overwrite: true);
        }
    }

    private string GameFileBackupDir(GameRecord record) =>
        Path.Combine(_layout.DataRoot, "Backup", "GameFiles", record.SteamAppId.ToString());

    /// <summary>Where an install's variants are kept for switching.</summary>
    private string GameFileStoreDir(GameRecord record, string setId) =>
        Path.Combine(_layout.DataRoot, "GameFiles", record.SteamAppId.ToString(), setId);

    private void DeleteStore(GameRecord record, string setId)
    {
        var dir = GameFileStoreDir(record, setId);
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }

    /// <summary>
    /// The proxy the loader should move to when it uses one the game's profile avoids (set up before the profile
    /// knew better), or null when it's fine or nothing else fits. Names taken by installed game files are skipped.
    /// </summary>
    /// <param name="record">The game.</param>
    /// <param name="imports">The exe's imported DLLs; read from the exe when null.</param>
    public string? BetterProxy(GameRecord record, IReadOnlyList<string>? imports = null)
    {
        var profile = _profiles.Find(record.AppId);
        if (profile == null || !profile.AvoidProxies.Contains(record.Proxy, StringComparer.OrdinalIgnoreCase))
            return null;
        try
        {
            imports ??= PeInfo.Read(record.ExePath).Imports;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidDataException)
        {
            return null;
        }
        var taken = record.GameFiles
            .Where(f => !f.Contains('/') && Path.GetExtension(f).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension);
        return ProxySelector.Candidates(imports, record.Architecture, profile.PreferredProxy)
            .FirstOrDefault(c => !taken.Contains(c, StringComparer.OrdinalIgnoreCase) &&
                                 !profile.AvoidProxies.Contains(c, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Moves the loader to <paramref name="proxy"/>: our DLL is taken out under its old name and deployed under the
    /// new one. Launch options still name the old DLL until <see cref="EnableAsync"/> rewrites them.
    /// </summary>
    public GameRecord MoveLoader(GameRecord record, string proxy)
    {
        if (record.Stage >= SetupStage.LoaderInstalled)
        {
            AsiDeployer.Remove(record.ExePath, record.Architecture, record.Proxy, _layout);
            AsiDeployer.Deploy(record.ExePath, record.Architecture, proxy, _layout);
        }
        var updated = record with { Proxy = proxy };
        _registry.Upsert(updated);
        return updated;
    }

    /// <summary>The launch options for a set-up game.</summary>
    public static string LaunchOptionsFor(GameRecord record)
    {
        var options = ProxySelector.LaunchOptions(record.Proxy, record.LaunchOptionsExtra, record.DllOverrides);
        return string.IsNullOrWhiteSpace(record.AppArguments) ? options : options + " " + record.AppArguments.Trim();
    }

    private static IProgress<double>? Report(IProgress<(string, double)>? progress, string step) =>
        progress == null ? null : new Progress<double>(p => progress.Report((step, p)));

    /// <summary>Finds a relative path under <paramref name="root"/> ignoring case at every step (SteamOS is case-sensitive).</summary>
    internal static string? FindCaseInsensitive(string root, string relative, bool directory)
    {
        var current = root;
        var parts = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var x = 0; x < parts.Length; x++)
        {
            var last = x == parts.Length - 1;
            if (!Directory.Exists(current))
                return null;
            var entries = last && !directory ? Directory.EnumerateFiles(current) : Directory.EnumerateDirectories(current);
            var match = entries.FirstOrDefault(e => Path.GetFileName(e).Equals(parts[x], StringComparison.OrdinalIgnoreCase));
            if (match == null)
                return null;
            current = match;
        }
        return current;
    }
}
