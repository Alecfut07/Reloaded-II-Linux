using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reloaded.Linux.Core.Profiles;

/// <summary>
/// Optional per-game data the community index doesn't carry. A game without a profile still works
/// with generic defaults. Profiles are data, not code: embedded JSON, overridable from the user's
/// <c>Profiles/</c> folder.
/// </summary>
public sealed record GameProfile
{
    /// <summary>Reloaded AppId (lowercase exe file name), e.g. <c>tsonic_win.exe</c>.</summary>
    public required string AppId { get; init; }

    /// <summary>Extra xxHash64 hashes (hex) to accept besides the community index's.</summary>
    public List<string> Hashes { get; init; } = [];

    /// <summary>Mods shown under "Featured" on the game page.</summary>
    public List<FeaturedMod> FeaturedMods { get; init; } = [];

    /// <summary>ASI loader proxy DLL to use instead of the generic pick (without <c>.dll</c>), e.g. <c>dsound</c>.</summary>
    public string? PreferredProxy { get; init; }

    /// <summary>
    /// Proxy names that break the game under Proton (e.g. Heroes' sound effects with the loader as <c>dsound</c>).
    /// Never chosen while another fits; a game already set up with one is moved by Repair.
    /// </summary>
    public List<string> AvoidProxies { get; init; } = [];

    /// <summary>Why <see cref="AvoidProxies"/> are avoided, shown on the game page while the loader still uses one.</summary>
    public string? AvoidProxiesReason { get; init; }

    /// <summary>Warnings shown before copying a file into the game folder (e.g. a DLL that breaks the game under Proton).</summary>
    public List<GameFileWarning> GameFileWarnings { get; init; } = [];

    /// <summary>
    /// Files written instead of (or besides) an archive's own when its game files are installed, e.g. an
    /// <c>alsoft.ini</c> tuned for this game when DSOAL is installed.
    /// </summary>
    public List<GameFileReplacement> GameFileReplacements { get; init; } = [];

    /// <summary>
    /// Plain names for an archive's variants (DSOAL's "Speakers" and "Headphones (HRTF)"), shown where one is chosen
    /// and on the game page, which switches between them.
    /// </summary>
    public List<GameFileVariantNames> GameFileVariants { get; init; } = [];

    /// <summary>The <see cref="GameFileVariants"/> entry for an install holding <paramref name="files"/>, if any.</summary>
    public GameFileVariantNames? VariantNamesFor(IEnumerable<string> files) =>
        GameFileVariants.FirstOrDefault(n => files.Contains(n.WhenFile, StringComparer.OrdinalIgnoreCase));

    /// <summary>Files in the game folder that conflict with mod loading.</summary>
    public List<ConflictFile> ConflictFiles { get; init; } = [];

    /// <summary>Folders relative to <c>%APPDATA%</c> to back up before the prefix is removed or rebuilt.</summary>
    public List<string> SaveDirs { get; init; } = [];

    /// <summary>
    /// Files written into the prefix's <c>%APPDATA%</c> if missing, before the first launch.
    /// Never overwritten. A save dir holding only these, untouched, needs no backup.
    /// </summary>
    public List<DefaultFile> DefaultFiles { get; init; } = [];

    /// <summary>Folders that must exist next to the exe (confirms the install and the Start In folder).</summary>
    public List<string> RequiredRelativeDirs { get; init; } = [];

    /// <summary>What mod authors ask of the load order, and which mods make others redundant.</summary>
    public List<ModRule> ModRules { get; init; } = [];

    /// <summary>
    /// Files written into a mod's user config folder (<c>User/Mods/&lt;ModId&gt;/</c>) when the mod is installed and
    /// the file is missing, e.g. a controller mapping a mod can only create with a Windows-only settings program.
    /// </summary>
    public List<ModDefaultFile> ModDefaultFiles { get; init; } = [];

    /// <summary>Known add-on packs (folders copied into other mods), with their authors' install instructions as data.</summary>
    public List<AddonPack> AddonPacks { get; init; } = [];

    /// <summary>Extra launch options placed before <c>%command%</c>, e.g. <c>PROTON_USE_WINED3D=1</c>.</summary>
    public string? LaunchOptionsExtra { get; init; }

    /// <summary>Serializer options for profile JSON (camelCase, comments and trailing commas allowed).</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

/// <summary>A mod recommended for a game.</summary>
/// <param name="Name">Display name.</param>
/// <param name="ModId">Reloaded mod id, used to resolve the package and its dependencies.</param>
public sealed record FeaturedMod(string Name, string ModId);

/// <summary>A file a mod needs in its user config folder, written if missing.</summary>
/// <param name="ModId">The mod.</param>
/// <param name="Path">Path relative to the mod's user config folder.</param>
/// <param name="Resource">Embedded resource name under <c>Profiles/</c> holding the bytes.</param>
/// <param name="Description">What it is, for the status line.</param>
public sealed record ModDefaultFile(string ModId, string Path, string Resource, string? Description = null);

/// <summary>A mod author's instructions, applied by the mod list.</summary>
public sealed record ModRule
{
    /// <summary>The mod the rule is about.</summary>
    public required string ModId { get; init; }

    /// <summary>Move it to the top of the load order when it's installed (e.g. SH:FE: "always first").</summary>
    public bool LoadFirst { get; init; }

    /// <summary>
    /// Mods this one already includes, by <c>ModName</c> (case-insensitive; mod ids aren't published for all of
    /// them). While this mod is on, those are flagged with <see cref="ObsoleteNote"/>.
    /// </summary>
    public List<string> Obsoletes { get; init; } = [];

    /// <summary>Text shown on a redundant mod, e.g. "Included in SH:FE; switch it off."</summary>
    public string? ObsoleteNote { get; init; }
}

/// <summary>
/// An add-on pack: an archive of folders, each meant to be dropped over an installed mod's folder (e.g. 4x GUI over
/// Widescreen Revamp and Definitive Character Visual Overhaul). Recognised when every folder in the archive is one
/// of <see cref="Parts"/>.
/// </summary>
public sealed record AddonPack
{
    /// <summary>Display name, e.g. "Sonic Heroes 4x GUI".</summary>
    public required string Name { get; init; }

    /// <summary>The folders, in the order to copy them.</summary>
    public List<AddonPackPart> Parts { get; init; } = [];
}

/// <summary>One folder of an <see cref="AddonPack"/>.</summary>
public sealed record AddonPackPart
{
    /// <summary>Folder name in the archive (case-insensitive).</summary>
    public required string Folder { get; init; }

    /// <summary>Mod whose folder it's copied into.</summary>
    public required string TargetModId { get; init; }

    /// <summary>That mod's name, for when it isn't installed.</summary>
    public string? TargetName { get; init; }

    /// <summary>What the folder is, e.g. "Sonic silhouette icons (optional)".</summary>
    public string? Label { get; init; }

    /// <summary>Selected by default (when its target is installed).</summary>
    public bool Include { get; init; }

    /// <summary>Folders sharing a group are alternatives: choosing one clears the others.</summary>
    public string? Group { get; init; }
}

/// <summary>A file in the game folder that conflicts with mod loading.</summary>
/// <param name="Path">Path relative to the game folder.</param>
/// <param name="Warning">Text shown to the user.</param>
/// <param name="Action">What the fix button does.</param>
public sealed record ConflictFile(string Path, string Warning, ConflictAction Action);

/// <summary>A warning about a file for the game folder.</summary>
/// <param name="File">File name relative to the game folder, any case.</param>
/// <param name="Warning">Text shown to the user.</param>
public sealed record GameFileWarning(string File, string Warning);

/// <summary>A file the profile supplies when an archive's game files are installed.</summary>
/// <param name="WhenFile">Applies when the chosen variant holds this file (any case), e.g. <c>dsoal-aldrv.dll</c>.</param>
/// <param name="Path">File written into the game folder, relative.</param>
/// <param name="Resource">Embedded resource name under <c>Profiles/</c> holding the exact bytes.</param>
/// <param name="VariantContains">Applies only when the variant's folder name contains this text (any case), e.g. <c>HRTF</c>.</param>
/// <param name="Description">Shown before installing.</param>
public sealed record GameFileReplacement(string WhenFile, string Path, string Resource, string? VariantContains = null, string? Description = null);

/// <summary>Names for the variants of archives holding <paramref name="WhenFile"/>.</summary>
/// <param name="WhenFile">A file the variants hold (any case), e.g. <c>dsoal-aldrv.dll</c>.</param>
/// <param name="Title">What choosing between them means, e.g. "DSOAL sound output".</param>
/// <param name="Labels">Checked in order; the first that matches names the variant.</param>
public sealed record GameFileVariantNames(string WhenFile, string Title, List<GameFileVariantLabel> Labels)
{
    /// <summary>The label for <paramref name="variant"/> (its folder name), or null when none matches.</summary>
    public string? LabelFor(string variant) =>
        Labels.FirstOrDefault(l => l.VariantContains == null || variant.Contains(l.VariantContains, StringComparison.OrdinalIgnoreCase))?.Label;
}

/// <summary>A variant's name.</summary>
/// <param name="Label">Shown instead of the folder name, e.g. "Speakers".</param>
/// <param name="VariantContains">Matches variants whose folder name contains this (any case); null matches any.</param>
public sealed record GameFileVariantLabel(string Label, string? VariantContains = null);

/// <summary>Fix for a <see cref="ConflictFile"/>.</summary>
public enum ConflictAction
{
    /// <summary>Rename to <c>&lt;name&gt;.disabled</c>.</summary>
    Disable,

    /// <summary>Move to the app's backup folder.</summary>
    Backup,
}

/// <summary>A file written into the prefix if missing.</summary>
/// <param name="Path">Path relative to <c>%APPDATA%</c> (<c>drive_c/users/steamuser/AppData/Roaming</c>).</param>
/// <param name="Resource">Embedded resource name under <c>Profiles/</c> holding the exact bytes.</param>
public sealed record DefaultFile(string Path, string Resource);
