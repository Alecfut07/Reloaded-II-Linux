namespace Reloaded.Linux.Core.Install;

/// <summary>Maps host paths to the Windows paths Wine/Proton programs see (the <c>Z:</c> drive is <c>/</c>).</summary>
public static class WinePath
{
    /// <summary><c>/home/deck/x y/z.dll</c> → <c>Z:\home\deck\x y\z.dll</c>.</summary>
    /// <exception cref="ArgumentException">Not an absolute Unix path.</exception>
    public static string FromHost(string hostPath)
    {
        if (!hostPath.StartsWith('/'))
            throw new ArgumentException($"Expected an absolute path, got \"{hostPath}\".", nameof(hostPath));
        return "Z:" + hostPath.Replace('/', '\\');
    }

    /// <summary><c>Z:\home\deck\z.dll</c> → <c>/home/deck/z.dll</c>. Null for other drives.</summary>
    public static string? ToHost(string winePath)
    {
        if (winePath.Length < 2 || char.ToUpperInvariant(winePath[0]) != 'Z' || winePath[1] != ':')
            return null;
        var rest = winePath[2..].Replace('\\', '/');
        return rest.StartsWith('/') ? rest : "/" + rest;
    }
}
