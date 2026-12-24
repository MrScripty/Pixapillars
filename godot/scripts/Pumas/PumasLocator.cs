using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Pixapillars.Pumas;

/// <summary>
/// Finds the Pumas backend running on this computer. Its port changes at every
/// launch, so the address comes from Pumas's own discovery command and is
/// confirmed by the backend before use.
/// </summary>
/// <param name="client">Talks to the backend that was found.</param>
/// <param name="command">Pumas's discovery command; null means the configured or installed one.</param>
/// <param name="appFolder">Where the Pumas desktop app keeps its settings; null means the usual place.</param>
public sealed class PumasLocator(PumasClient client, string? command = null, string? appFolder = null)
{
    public const string AddressVariable = "PIXAPILLARS_PUMAS_URL";
    public const string CommandVariable = "PIXAPILLARS_PUMAS_RPC";
    private const int MaxCommandOutput = 256 * 1024;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    /// <summary>The installed Pumas desktop app, or null.</summary>
    public static string? DesktopApp => new[]
    {
        "/opt/Pumas Library/pumas-library-electron",
        "/usr/bin/pumas-library-electron",
    }.FirstOrDefault(File.Exists);

    /// <summary>Returns the running backend, or null when there is none.</summary>
    public async Task<PumasEndpoint?> FindAsync(string? chosenAddress, CancellationToken cancellationToken)
    {
        // An address someone typed or configured is used as given: falling back
        // to another server would hide that the chosen one is down.
        var configured = Environment.GetEnvironmentVariable(AddressVariable);
        var address = string.IsNullOrWhiteSpace(chosenAddress) ? configured : chosenAddress;
        if (!string.IsNullOrWhiteSpace(address))
        {
            return PumasContract.TryLoopbackUri(address, out var uri)
                ? await client.DescribeAsync(uri, cancellationToken).ConfigureAwait(false)
                : throw new PumasException("That address isn't on this computer. Use something like 127.0.0.1:8080.");
        }

        if ((command ?? FindCommand()) is not { } discovery)
        {
            return null;
        }

        // The library of the desktop app is asked for by name first. The list
        // of all libraries can't be relied on alone: Pumas refuses to give it
        // when more than 4096 were ever registered, which its own tests manage.
        var known = AppLibraries(appFolder ?? UsualAppFolder);
        foreach (var root in known)
        {
            if (await DescribeAsync(discovery, root, cancellationToken).ConfigureAwait(false) is { } endpoint)
            {
                return endpoint;
            }
        }

        var listing = await RunAsync(discovery, ["--discover-local"], cancellationToken).ConfigureAwait(false);
        foreach (var root in ReadyLibraries(listing).Except(known))
        {
            if (await DescribeAsync(discovery, root, cancellationToken).ConfigureAwait(false) is { } endpoint)
            {
                return endpoint;
            }
        }

        return null;
    }

    /// <summary>The library folders the Pumas desktop app may be using: the one chosen in it, and its default.</summary>
    public static IReadOnlyList<string> AppLibraries(string appFolder)
    {
        var chosen = Environment.GetEnvironmentVariable("PUMAS_LAUNCHER_ROOT");
        string? saved = null;
        try
        {
            var settings = PumasContract.ParseObject(File.ReadAllBytes(Path.Combine(appFolder, "launcher-root.json")), "Pumas's settings");
            saved = PumasContract.Text(settings, "launcherRoot");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PumasException)
        {
            // Nothing was chosen there, or it can't be read. The other ways remain.
        }

        return new[] { chosen, saved, appFolder }.OfType<string>().Where(Directory.Exists).Distinct().ToArray();
    }

    public static IReadOnlyList<string> ReadyLibraries(byte[]? listing)
    {
        if (listing is null)
        {
            return [];
        }

        try
        {
            var root = PumasContract.ParseObject(listing, "the list of libraries");
            return (root["libraries"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Where(library => PumasContract.Text(library["owner"] as JsonObject, "status") == "ready")
                .Select(library => PumasContract.Text(library, "library_root"))
                .OfType<string>()
                .ToArray();
        }
        catch (PumasException)
        {
            return [];
        }
    }

    private static string UsualAppFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "pumas-library-electron");

    /// <summary>Returns the backend that serves a library, or null when it isn't running.</summary>
    private async Task<PumasEndpoint?> DescribeAsync(string discovery, string root, CancellationToken cancellationToken)
    {
        var described = await RunAsync(discovery, ["--describe-local-http", "--launcher-root", root], cancellationToken).ConfigureAwait(false);
        if (described is null)
        {
            return null;
        }

        try
        {
            var advertised = PumasContract.ParseAdvertisement(described);
            return await client.DescribeAsync(advertised.BaseUri, cancellationToken).ConfigureAwait(false);
        }
        catch (PumasException)
        {
            // Its backend has gone; that of another library may still be running.
            return null;
        }
    }

    private static string? FindCommand()
    {
        var configured = Environment.GetEnvironmentVariable(CommandVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? configured : null;
        }

        const string installed = "/opt/Pumas Library/resources/pumas-rpc";
        if (File.Exists(installed))
        {
            return installed;
        }

        var name = OperatingSystem.IsWindows() ? "pumas-rpc.exe" : "pumas-rpc";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }

    private static async Task<byte[]?> RunAsync(string command, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(command)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new PumasException("Pixapillars couldn't run Pumas's discovery command.", error);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CommandTimeout);
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            using var output = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await process.StandardOutput.BaseStream.ReadAsync(chunk, deadline.Token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > MaxCommandOutput)
                {
                    throw new PumasException("Pumas's discovery command sent too much data.");
                }

                output.Write(chunk, 0, read);
            }

            await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? output.ToArray() : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PumasException("Pumas's discovery command took too long.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
