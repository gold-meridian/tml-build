using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.Common;

/// <summary>
///     Represents a cached version repository on disk.
/// </summary>
/// <param name="RootDirectory">
///     The root directory of this version cache.
/// </param>
/// <param name="LastUpdated">
///     The last time the release list was updated.
/// </param>
/// <param name="GitHubReleases">The known GitHub releases.</param>
/// <param name="StableVersion">The latest stable version.</param>
/// <param name="PreviewVersion">The latest preview version.</param>
/// <param name="SteamPath">The path to the Steam version, if present.</param>
/// <param name="DevPath">The path to the developer version, if present.</param>
public readonly record struct VersionCache(
    string RootDirectory,
    DateTime LastUpdated,
    List<VersionCache.Release> GitHubReleases,
    ModLoaderVersion StableVersion,
    ModLoaderVersion PreviewVersion,
    string? SteamPath,
    string? DevPath
)
{
    /// <summary>
    ///     A release object known by the cache.
    /// </summary>
    public readonly record struct Release(
        ModLoaderVersion Version,
        string DownloadUrl
    );

    /// <summary>
    ///     The directory where extracted GitHub release zips are stored.
    /// </summary>
    public string ExtractDir => Path.Combine(RootDirectory, "versions");

    /// <summary>
    ///     Whether a version is known by this cache.
    /// </summary>
    public bool IsVersionKnown(ModLoaderVersion version)
    {
        return GitHubReleases.Any(x => x.Version == version);
    }

    /// <summary>
    ///     Whether the version has been extracted to disk.
    /// </summary>
    public bool IsVersionExtracted(ModLoaderVersion version)
    {
        return GetTargetsPath(version) is not null;
    }

    /// <summary>
    ///     Gets the extraction directory for a specific version.
    /// </summary>
    public string GetVersionExtractDir(ModLoaderVersion version)
    {
        var current = Path.Combine(ExtractDir, version.ToString());
        return FindInstallation(current)
            ?? FindInstallation(Path.Combine(RootDirectory, version.ToString()))
            ?? current;
    }

    public string? GetTargetsPath(ModLoaderVersion version)
    {
        var path = GetVersionExtractDir(version);
        return HasFiles(path) ? Path.Combine(path, "tMLMod.targets") : null;
    }

    /// <summary>
    ///     Resolves the path to tMLMod.targets for a local (Steam/dev) version.
    ///     <br />
    ///     Returns null if the path is not set or the file doesn't exist.
    /// </summary>
    public string? GetLocalTargetsPath(string? localPath)
    {
        var directory = localPath is null ? null : FindInstallation(localPath);
        return directory is null ? null : Path.Combine(directory, "tMLMod.targets");
    }

    internal string DownloadUrl(ModLoaderVersion version)
    {
        var known = GitHubReleases.FirstOrDefault(x => x.Version == version);
        if (known.DownloadUrl is not null)
        {
            return known.DownloadUrl;
        }

        if (version == ModLoaderVersion.Unknown || version.Patch < 0 || version.Build < 0)
        {
            throw new ArgumentException($"Expected a four-part version, got '{version}'");
        }

        return $"https://github.com/tModLoader/tModLoader/releases/download/v{version.Major}.{version.Minor:00}.{version.Patch}.{version.Build}/tModLoader.zip";
    }

    public async Task EnsureVersionExtractedAsync(ModLoaderVersion version)
    {
        if (IsVersionExtracted(version))
        {
            return;
        }

        Directory.CreateDirectory(ExtractDir);

        var destination = Path.Combine(ExtractDir, version.ToString());
        using var guard = CacheFiles.Acquire(destination);
        if (IsVersionExtracted(version))
        {
            return;
        }

        var url = DownloadUrl(version);
        var staging = destination + "." + Guid.NewGuid().ToString("N");
        var archive = staging + ".zip";
        try
        {
            await DownloadArchiveAsync(url, archive).ConfigureAwait(false);
            ZipFile.ExtractToDirectory(archive, staging);

            if (FindInstallation(staging) is null)
            {
                throw new InvalidDataException($"Missing or empty tModLoader.dll or tMLMod.targets in {url}");
            }

            // TODO: for testing but probably not needed in prod
            if (Directory.Exists(destination))
            {
                Directory.Move(destination, staging + ".incomplete");
            }

            Directory.Move(staging, destination);
        }
        finally
        {
            File.Delete(archive);

            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private static async Task DownloadArchiveAsync(string url, string archive)
    {
        using var downloadTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));

        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("tml-build");

        var buffer = new byte[81920];
        for (var attempt = 1;; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(downloadTimeout.Token);
            if (attempt < 3)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
            }

            try
            {
                HttpResponseMessage result;
                try
                {
                    result = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                }
                catch (HttpRequestException) when (attempt < 3 && !downloadTimeout.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), downloadTimeout.Token).ConfigureAwait(false);
                    continue;
                }

                using var response = result;
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode is 408 or >= 500 && attempt < 3)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(attempt), downloadTimeout.Token).ConfigureAwait(false);
                        continue;
                    }

                    throw new HttpRequestException($"Could not download {url}: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                }

                using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var file = File.Create(archive);
                while (true)
                {
                    var count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false);
                    if (count == 0)
                    {
                        return;
                    }

                    file.Write(buffer, 0, count);
                    if (file.Position >= 1024 * 1024 && file.Position - count < 1024 * 1024)
                    {
                        timeout.CancelAfter(Timeout.Infinite);
                    }
                }
            }
            catch (OperationCanceledException ex)
            {
                if (downloadTimeout.IsCancellationRequested || attempt >= 3)
                {
                    throw new TimeoutException($"Timed out downloading {url}", ex);
                }
            }
            catch (IOException) when (attempt < 3 && !downloadTimeout.IsCancellationRequested) { }
        }
    }

    internal static string? FindInstallation(string root)
    {
        if (HasFiles(root))
        {
            return root;
        }

        var build = Path.Combine(root, "Build");
        return HasFiles(build) ? build : null;
    }

    private static bool HasFiles(string path)
    {
        return IsNonEmpty(Path.Combine(path, "tModLoader.dll"))
            && IsNonEmpty(Path.Combine(path, "tMLMod.targets"));

        static bool IsNonEmpty(string file)
        {
            var info = new FileInfo(file);
            return info is { Exists: true, Length: > 0 };
        }
    }
}
