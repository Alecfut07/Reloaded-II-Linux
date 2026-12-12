using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;

namespace Reloaded.Linux.Tests.Install;

public sealed class DotNetRuntimeInstallerTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-dotnet-").FullName;
    private string Pfx => Path.Combine(_tmp, "compatdata", "123", "pfx");

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private static readonly byte[] RuntimeZip = ZipFixture.Make(
        ("dotnet.exe", "host"),
        ("host/fxr/9.0.23/hostfxr.dll", "fxr"),
        ("shared/Microsoft.NETCore.App/9.0.23/System.Private.CoreLib.dll", "core"));

    private static readonly byte[] DesktopZip = ZipFixture.Make(
        ("shared/Microsoft.WindowsDesktop.App/9.0.23/PresentationCore.dll", "wpf"));

    /// <summary>The shape of Microsoft's releases.json (trimmed to what we read).</summary>
    private static string Metadata(string runtimeHash, string desktopHash) => $$"""
        {
          "channel-version": "9.0",
          "releases": [
            {
              "release-version": "9.0.23",
              "runtime": { "version": "9.0.23", "files": [
                { "name": "dotnet-runtime-win-x64.zip", "rid": "win-x64", "url": "https://x.invalid/dotnet-runtime-9.0.23-win-x64.zip", "hash": "{{new string('0', 128)}}" },
                { "name": "dotnet-runtime-win-x86.exe", "rid": "win-x86", "url": "https://x.invalid/dotnet-runtime-9.0.23-win-x86.exe", "hash": "{{new string('0', 128)}}" },
                { "name": "dotnet-runtime-win-x86.zip", "rid": "win-x86", "url": "https://x.invalid/dotnet-runtime-9.0.23-win-x86.zip", "hash": "{{runtimeHash}}" }
              ] },
              "windowsdesktop": { "version": "9.0.23", "files": [
                { "name": "windowsdesktop-runtime-win-x86.zip", "rid": "win-x86", "url": "https://x.invalid/windowsdesktop-runtime-9.0.23-win-x86.zip", "hash": "{{desktopHash}}" }
              ] }
            },
            { "release-version": "9.0.22" }
          ]
        }
        """;

    [Fact]
    public void SelectsNewestZipsForTheArchitecture()
    {
        // Act
        var (version, archives) = DotNetRuntimeInstaller.SelectArchives(Metadata("aa", "bb"), PeArchitecture.X86);

        // Assert
        Assert.Equal("9.0.23", version);
        Assert.Equal(["dotnet-runtime-9.0.23-win-x86.zip", "windowsdesktop-runtime-9.0.23-win-x86.zip"], archives.Select(a => a.Name));
        Assert.Throws<InvalidDataException>(() => DotNetRuntimeInstaller.SelectArchives(Metadata("aa", "bb"), PeArchitecture.X64)); // no desktop x64 zip
    }

    [Fact]
    public async Task InstallsBothFrameworksIntoProgramFilesX86()
    {
        // Arrange
        var http = new FakeHttp()
            .Serve(DotNetRuntimeInstaller.MetadataUrl(), Metadata(ZipFixture.Sha512(RuntimeZip), ZipFixture.Sha512(DesktopZip)))
            .Serve("https://x.invalid/dotnet-runtime-9.0.23-win-x86.zip", RuntimeZip)
            .Serve("https://x.invalid/windowsdesktop-runtime-9.0.23-win-x86.zip", DesktopZip);
        Assert.False(DotNetRuntimeInstaller.IsInstalled(Pfx, PeArchitecture.X86));

        // Act
        var version = await DotNetRuntimeInstaller.InstallAsync(http.Client(), Pfx, PeArchitecture.X86, Path.Combine(_tmp, "work"));

        // Assert
        Assert.Equal("9.0.23", version);
        Assert.True(DotNetRuntimeInstaller.IsInstalled(Pfx, PeArchitecture.X86));
        Assert.False(DotNetRuntimeInstaller.IsInstalled(Pfx, PeArchitecture.X64));
        Assert.True(File.Exists(Path.Combine(Pfx, "drive_c", "Program Files (x86)", "dotnet", "dotnet.exe")));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_tmp, "work")));
    }

    [Fact]
    public async Task TamperedZipFailsAndInstallsNothing()
    {
        // Arrange
        var http = new FakeHttp()
            .Serve(DotNetRuntimeInstaller.MetadataUrl(), Metadata(ZipFixture.Sha512(DesktopZip), ZipFixture.Sha512(DesktopZip)))
            .Serve("https://x.invalid/dotnet-runtime-9.0.23-win-x86.zip", RuntimeZip);

        // Act & Assert
        await Assert.ThrowsAsync<HashMismatchException>(() =>
            DotNetRuntimeInstaller.InstallAsync(http.Client(), Pfx, PeArchitecture.X86, Path.Combine(_tmp, "work")));
        Assert.False(Directory.Exists(DotNetRuntimeInstaller.DotNetRoot(Pfx, PeArchitecture.X86)));
    }

    [Fact]
    public void TooOldFrameworkIsNotEnough()
    {
        // Arrange
        var root = DotNetRuntimeInstaller.DotNetRoot(Pfx, PeArchitecture.X86);
        Directory.CreateDirectory(Path.Combine(root, "host", "fxr", "9.0.7"));
        File.WriteAllText(Path.Combine(root, "host", "fxr", "9.0.7", "hostfxr.dll"), "");
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", "9.0.7"));
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App", "9.0.7"));

        // Act & Assert
        Assert.False(DotNetRuntimeInstaller.IsInstalled(Pfx, PeArchitecture.X86));
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", "9.0.23"));
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App", "9.0.23"));
        Assert.True(DotNetRuntimeInstaller.IsInstalled(Pfx, PeArchitecture.X86));
    }

    /// <summary>Opt-in (RL_REAL_DOTNET=1): downloads the real x86 runtime zips from Microsoft and checks the result.</summary>
    [Fact]
    public async Task RealDownloadInstallsUsableRuntime()
    {
        if (Environment.GetEnvironmentVariable("RL_REAL_DOTNET") != "1")
            return;

        // Act
        using var http = new HttpClient();
        var version = await DotNetRuntimeInstaller.InstallAsync(http, Pfx, PeArchitecture.X86, Path.Combine(_tmp, "work"));

        // Assert
        Assert.True(DotNetRuntimeInstaller.IsInstalled(Pfx, PeArchitecture.X86));
        var root = DotNetRuntimeInstaller.DotNetRoot(Pfx, PeArchitecture.X86);
        Assert.Equal(PeArchitecture.X86, PeInfo.Read(Path.Combine(root, "dotnet.exe")).Architecture);
        Assert.True(Directory.Exists(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App", version)));
    }
}
