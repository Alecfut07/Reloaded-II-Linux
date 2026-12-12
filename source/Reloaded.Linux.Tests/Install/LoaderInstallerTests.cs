using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;

namespace Reloaded.Linux.Tests.Install;

public sealed class LoaderInstallerTests : IDisposable
{
    private const string Url = "https://example.invalid/Release.zip";
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-loader-").FullName;
    private HostLayout Layout => new(Path.Combine(_tmp, "data"));

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    /// <summary>Same shape as the real Release.zip, including its upper-case Loader/X86 and Loader/X64.</summary>
    private static byte[] FakeRelease(string marker = "v1") => ZipFixture.Make(
        ("Reloaded-II.exe", marker),
        ("Loader/X86/Reloaded.Mod.Loader.dll", "x86"),
        ("Loader/X86/Reloaded.Mod.Loader.runtimeconfig.json", "{}"),
        ("Loader/X86/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll", "boot86"),
        ("Loader/X64/Reloaded.Mod.Loader.dll", "x64"),
        ("Loader/X64/Reloaded.Mod.Loader.runtimeconfig.json", "{}"),
        ("Loader/X64/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll", "boot64"),
        ("Loader/Asi/UltimateAsiLoader.7z", "asi"));

    [Fact]
    public async Task InstallsVerifiedReleaseWithLowerCaseLoaderFolders()
    {
        // Arrange
        var zip = FakeRelease();
        var release = new LoaderRelease("1.0", Url, ZipFixture.Sha256(zip));
        var http = new FakeHttp().Serve(Url, zip);

        // Act
        await LoaderInstaller.InstallAsync(http.Client(), Layout, release);

        // Assert
        Assert.True(LoaderInstaller.IsInstalled(Layout, release));
        Assert.Equal("boot86", File.ReadAllText(AsiDeployer.BootstrapperDll(Layout, PeArchitecture.X86)));
        Assert.Equal(["Asi", "x64", "x86"], Directory.EnumerateDirectories(Path.Combine(Layout.ReloadedDir, "Loader")).Select(Path.GetFileName).Order());
        Assert.False(LoaderInstaller.IsInstalled(Layout, release with { Version = "2.0" }));
        Assert.Single(Directory.EnumerateFileSystemEntries(Layout.DataRoot)); // no leftovers
    }

    [Fact]
    public async Task HashMismatchKeepsThePreviousInstall()
    {
        // Arrange
        var good = FakeRelease("good");
        var release = new LoaderRelease("1.0", Url, ZipFixture.Sha256(good));
        await LoaderInstaller.InstallAsync(new FakeHttp().Serve(Url, good).Client(), Layout, release);
        var tampered = new FakeHttp().Serve(Url, FakeRelease("tampered"));

        // Act & Assert
        await Assert.ThrowsAsync<HashMismatchException>(() =>
            LoaderInstaller.InstallAsync(tampered.Client(), Layout, release with { Version = "1.1" }));
        Assert.Equal("good", File.ReadAllText(Path.Combine(Layout.ReloadedDir, "Reloaded-II.exe")));
        Assert.True(LoaderInstaller.IsInstalled(Layout, release));
    }

    [Fact]
    public async Task IncompleteReleaseIsRejected()
    {
        // Arrange
        var zip = ZipFixture.Make(("Reloaded-II.exe", "x"));
        var release = new LoaderRelease("1.0", Url, ZipFixture.Sha256(zip));

        // Act & Assert
        var e = await Assert.ThrowsAsync<InvalidDataException>(() =>
            LoaderInstaller.InstallAsync(new FakeHttp().Serve(Url, zip).Client(), Layout, release));
        Assert.Contains("Loader/x86/Reloaded.Mod.Loader.dll", e.Message);
        Assert.False(Directory.Exists(Layout.ReloadedDir));
    }

    /// <summary>
    /// Opt-in: set RL_REAL_RELEASE_ZIP to a downloaded upstream Release.zip (pinned in LoaderRelease.Default) to check
    /// the real layout and that the real UltimateAsiLoader.7z can be read. Skipped silently otherwise.
    /// </summary>
    [Fact]
    public async Task RealReleaseInstallsAndDeploys()
    {
        var path = Environment.GetEnvironmentVariable("RL_REAL_RELEASE_ZIP");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;

        // Arrange
        var release = LoaderRelease.Default;
        var http = new FakeHttp().Serve(release.Url, await File.ReadAllBytesAsync(path));
        var exe = Path.Combine(_tmp, "game", "game.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        await File.WriteAllTextAsync(exe, "");

        // Act
        await LoaderInstaller.InstallAsync(http.Client(), Layout, release);
        var x86 = AsiDeployer.Deploy(exe, PeArchitecture.X86, "dsound", Layout);
        var x64 = AsiDeployer.Deploy(exe, PeArchitecture.X64, "version", Layout);

        // Assert
        Assert.True(LoaderInstaller.IsInstalled(Layout, release));
        Assert.Equal(PeArchitecture.X86, PeInfo.Read(x86.ProxyPath).Architecture);
        Assert.Equal(PeArchitecture.X64, PeInfo.Read(x64.ProxyPath).Architecture);
        Assert.Equal(PeArchitecture.X64, PeInfo.Read(x64.BootstrapperPath).Architecture); // the x64 deploy replaced the .asi
    }
}
