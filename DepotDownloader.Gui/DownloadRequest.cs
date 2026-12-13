using System.Globalization;

namespace DepotDownloader.Gui;

internal enum LoginMode { Anonymous, Account, Qr }

// A job contains no password, token, or authentication code. Every argument is a separate token.
internal sealed record DownloadRequest(
    string CliPath, uint AppId, uint? DepotId, ulong? ManifestId,
    string Directory, string Branch, int MaxDownloads, bool Validate, bool ManifestOnly, bool ListBuilds,
    LoginMode Login = LoginMode.Anonymous, string Username = "", bool RememberSession = false)
{
    public IReadOnlyList<string> Arguments()
    {
        var args = new List<string> { "-json", "-app", AppId.ToString(CultureInfo.InvariantCulture) };
        if (DepotId is uint depot)
            args.AddRange(["-depot", depot.ToString(CultureInfo.InvariantCulture)]);
        if (ManifestId is ulong manifest)
            args.AddRange(["-manifest", manifest.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["-branch", Branch]);
        if (Login == LoginMode.Account)
            args.AddRange(["-username", Username]);
        else if (Login == LoginMode.Qr)
            args.Add("-qr");
        if (Login != LoginMode.Anonymous && RememberSession)
            args.Add("-remember-password");
        if (ListBuilds)
        {
            args.Add("-list-builds");
            return args;
        }
        args.AddRange(["-dir", Directory, "-max-downloads", MaxDownloads.ToString(CultureInfo.InvariantCulture), "-progress-interval", "1"]);
        if (Validate) args.Add("-validate");
        if (ManifestOnly) args.Add("-manifest-only");
        return args;
    }

    public static string LocateCli()
    {
        var name = OperatingSystem.IsWindows() ? "DepotDownloader.exe" : "DepotDownloader";
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        // Prefer a CLI bundled beside the frontend. For a source checkout, find the
        // sibling project output rather than relying on the launch working directory.
        foreach (var candidate in new[] { name, "DepotDownloader.dll" })
        {
            var path = Path.Combine(here.FullName, candidate);
            if (File.Exists(path)) return path;
        }

        for (DirectoryInfo? current = here; current != null; current = current.Parent)
        {
            var project = Path.Combine(current.FullName, "DepotDownloader", "DepotDownloader.csproj");
            if (!File.Exists(project)) continue;
#if DEBUG
            string[] configurations = ["Debug", "Release"];
#else
            string[] configurations = ["Release", "Debug"];
#endif
            foreach (var config in configurations)
            {
                var path = Path.Combine(current.FullName, "DepotDownloader", "bin", config, "net10.0", "DepotDownloader.dll");
                if (File.Exists(path)) return path;
            }
            break;
        }

        return "";
    }
}
