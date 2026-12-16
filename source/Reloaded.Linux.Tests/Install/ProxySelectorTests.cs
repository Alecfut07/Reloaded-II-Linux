using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;

namespace Reloaded.Linux.Tests.Install;

public class ProxySelectorTests
{
    [Fact]
    public void HeroesStyleImportsPickDsoundNeverD3d8()
    {
        // Arrange: a D3D8 + DirectSound game that also imports version and winmm.
        string[] imports = ["KERNEL32.dll", "d3d8.dll", "DSOUND.dll", "WINMM.dll", "VERSION.dll", "DINPUT8.dll"];

        // Act
        var candidates = ProxySelector.Candidates(imports, PeArchitecture.X86);

        // Assert
        Assert.Equal(["dsound", "winmm", "version", "dinput8"], candidates);
    }

    [Fact]
    public void X64D3d11GameNeverGetsDxgiOrD3d11()
    {
        // Act
        var candidates = ProxySelector.Candidates(["d3d11.dll", "dxgi.dll", "version.dll", "XINPUT1_3.dll"], PeArchitecture.X64);

        // Assert
        Assert.Equal(["version"], candidates);
    }

    [Fact]
    public void ProfilePinWinsWhenUsable()
    {
        // Act
        var pinned = ProxySelector.Candidates(["dsound.dll", "winmm.dll"], PeArchitecture.X86, "winmm.dll");
        var unusablePin = ProxySelector.Candidates(["dsound.dll"], PeArchitecture.X86, "d3d8");

        // Assert
        Assert.Equal(["winmm", "dsound"], pinned);
        Assert.Equal(["dsound"], unusablePin);
    }

    [Fact]
    public void NothingFitsForUnknownArchitectureOrNoImports()
    {
        // Act & Assert
        Assert.Empty(ProxySelector.Candidates(["dsound.dll"], PeArchitecture.Other));
        Assert.Empty(ProxySelector.Candidates(["d3d9.dll"], PeArchitecture.X86));
    }

    [Fact]
    public void LaunchOptionsOverrideTheProxy()
    {
        // Act & Assert
        Assert.Equal("WINEDLLOVERRIDES=\"dsound=n,b\" %command%", ProxySelector.LaunchOptions("DSOUND.dll"));
        Assert.Equal("WINEDLLOVERRIDES=\"winmm=n,b\" PROTON_USE_WINED3D=1 %command%", ProxySelector.LaunchOptions("winmm", " PROTON_USE_WINED3D=1 "));
    }

    [Fact]
    public void AvoidedProxiesComeLast()
    {
        // Act
        var candidates = ProxySelector.Candidates(["dsound.dll", "winmm.dll", "dinput8.dll"], PeArchitecture.X86, "dsound", ["DSOUND.dll"]);
        var onlyAvoided = ProxySelector.Candidates(["dsound.dll"], PeArchitecture.X86, avoid: ["dsound"]);

        // Assert
        Assert.Equal(["winmm", "dinput8", "dsound"], candidates);
        Assert.Equal(["dsound"], onlyAvoided);
    }
}
