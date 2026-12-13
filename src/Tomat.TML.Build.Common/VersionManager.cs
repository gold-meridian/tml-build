using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Octokit;
using Tomat.TML.Build.Common.Shared;
using Tomat.TML.Build.Common.Utilities;
using FileMode = System.IO.FileMode;

namespace Tomat.TML.Build.Common;

/// <summary>
///     Manages and records known tModLoader versions.  Can resolve and cache as
///     requested.
/// </summary>
public static class VersionManager
{
    private const string cached_versions = "cached_versions";
    private const string alias_props_file = "version-aliases.props";

    public static string DefaultCacheDir => Platform.GetAppDir();

    public static VersionCache ReadOrCreateVersionCache(
        string versionCacheDir,
        string? requestedVersion = null,
        ILogWrapper? log = null
    )
    {
        var cache = ReadCachedVersions(versionCacheDir);
        if (requestedVersion is null or "stable" or "preview")
        {
            RefreshCache(ref cache, TimeSpan.FromDays(1), log, ResolveVersions);
        }

        return cache;
    }

    public static VersionCache ReadCachedVersions(string directory)
    {
        Directory.CreateDirectory(directory);

        if (File.Exists(Path.Combine(directory, cached_versions)))
        {
            try
            {
                return ReadCache(directory);
            }
            catch (Exception e) when (e is EndOfStreamException or InvalidDataException or FormatException or ArgumentException) { }
        }

        return new VersionCache(
            directory,
            DateTime.MinValue,
            [],
            ModLoaderVersion.Unknown,
            ModLoaderVersion.Unknown,
            Platform.GetSteamGamePath("tModLoader"),
            Platform.GetSteamGamePath("tModLoaderDev")
        );
    }

    public static bool RefreshCache(ref VersionCache cache, TimeSpan? cooldown)
    {
        return RefreshCache(ref cache, cooldown, null, ResolveVersions);
    }

    internal static bool RefreshCache(
        ref VersionCache cache,
        TimeSpan? cooldown,
        ILogWrapper? log,
        Func<VersionCache, VersionCache> fetch
    )
    {
        if (IsFresh(cache, cooldown))
        {
            return false;
        }

        var file = Path.Combine(cache.RootDirectory, cached_versions);
        using var guard = CacheFiles.Acquire(file);

        cache = ReadCachedVersions(cache.RootDirectory);
        if (IsFresh(cache, cooldown))
        {
            return false;
        }

        var retryFile = file + ".retry";
        if (cooldown.HasValue && File.Exists(retryFile) && long.TryParse(File.ReadAllText(retryFile), out var ticks) && ticks > DateTime.UtcNow.Ticks)
        {
            if (cache.LastUpdated == DateTime.MinValue)
            {
                throw new InvalidOperationException($"tModLoader release lookup failed recently.  Retry after {new DateTime(ticks, DateTimeKind.Utc):u} or specify a version.");
            }

            return false;
        }

        VersionCache updated;
        try
        {
            updated = fetch(cache);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or InvalidDataException or XmlException)
        {
            var retry = DateTime.UtcNow.AddMinutes(5);
            if (ex is RateLimitExceededException limit && limit.Reset.UtcDateTime > retry)
            {
                retry = limit.Reset.UtcDateTime;
            }

            File.WriteAllText(retryFile, retry.Ticks.ToString());
            if (cache.LastUpdated == DateTime.MinValue || !cooldown.HasValue)
            {
                throw new InvalidOperationException($"Could not refresh tModLoader releases.  Retry after {retry:u} or specify a version.  {ex.Message}", ex);
            }

            log?.Warn($"Using cached tModLoader releases from {cache.LastUpdated:u}.  Will retry after {retry:u}.  {ex.Message}");
            return false;
        }

        CacheFiles.Publish(file, x => WriteCache(updated, x));
        File.Delete(retryFile);
        cache = updated;
        return true;

        static bool IsFresh(VersionCache value, TimeSpan? age)
        {
            return age.HasValue && DateTime.Now - value.LastUpdated < age.Value;
        }
    }

    /// <summary>
    ///     Resolves a version alias or concrete version string against the
    ///     cache, ensuring the corresponding nupkg exists in the local feed.
    ///     <br />
    ///     Also (re)writes the alias props file so Sdk.props can read it at
    ///     evaluation time on the next restore/build.
    /// </summary>
    /// <param name="cache">The current version cache.</param>
    /// <param name="versionInput">
    ///     A version alias ("stable", "preview") or a concrete version string
    ///     (e.g. "1.4.4.9").  "steam" and "dev" are handled separately and do
    ///     not go through the NuGet feed.
    /// </param>
    /// <returns>
    ///     The resolved <see cref="ModLoaderVersion"/>, or
    ///     <see cref="ModLoaderVersion.Unknown"/> for local versions.
    /// </returns>
    public static async Task<ModLoaderVersion> EnsureVersionReadyAsync(
        ILogWrapper log,
        VersionCache cache,
        string versionInput
    )
    {
        // Always (re)write alias props so Sdk.props has fresh data.
        WriteAliasProps(log, cache);

        // Local versions are resolved via direct Import, not the NuGet feed.
        if (versionInput is "steam" or "dev")
        {
            return ModLoaderVersion.Unknown;
        }

        var version = ResolveAlias(cache, versionInput);
        if (version == ModLoaderVersion.Unknown)
        {
            throw new ArgumentException(
                $"Could not resolve tML version '{versionInput}'. " +
                "Check that the version exists on GitHub or use 'stable'/'preview'."
            );
        }

        await cache.EnsureVersionPackagedAsync(version);
        return version;
    }

    /// <summary>
    ///     Resolves a version alias or concrete string to a
    ///     <see cref="ModLoaderVersion"/>.
    /// </summary>
    public static ModLoaderVersion ResolveAlias(VersionCache cache, string versionInput)
    {
        return versionInput switch
        {
            "stable" => cache.StableVersion,
            "preview" => cache.PreviewVersion,
            _ when ModLoaderVersion.TryParse(versionInput, out var v) => v,
            _ => ModLoaderVersion.Unknown,
        };
    }

    /// <summary>
    ///     Writes the <c>version-aliases.props</c> file into the cache root so
    ///     that Sdk.props can expand alias properties at evaluation time.
    ///     <br />
    ///     Also includes the Steam and dev targets paths for direct-import use.
    /// </summary>
    public static void WriteAliasProps(ILogWrapper log, VersionCache cache, string? aliasPropsFile = null)
    {
        var steamTargets = cache.GetLocalTargetsPath(cache.SteamPath) ?? string.Empty;
        var devTargets = cache.GetLocalTargetsPath(cache.DevPath) ?? string.Empty;

        // null paths aren't warnings but failure to parse is.
        var steamVersion = default(string);
        var steamPurpose = default(BuildPurpose?);
        if (cache.SteamPath is null)
        {
            log.Info("Steam path is null, skipping Steam version and purpose");
        }
        else if (LocalBuildRevision.TryGetFromModule(log, Path.Combine(cache.SteamPath, "tModLoader.dll"), out var revision))
        {
            steamVersion = revision.TmlVersion.ToString();
            steamPurpose = revision.BuildPurpose;
        }
        else
        {
            log.Warn("Failed to parse Steam tModLoader.dll, skipping Steam version and purpose");
        }

        var devVersion = default(string);
        var devPurpose = default(BuildPurpose?);
        if (cache.DevPath is null)
        {
            log.Info("Dev path is null, skipping dev version and purpose");
        }
        else if (LocalBuildRevision.TryGetFromModule(log, Path.Combine(cache.DevPath, "tModLoader.dll"), out var revision))
        {
            devVersion = revision.TmlVersion.ToString();
            devPurpose = revision.BuildPurpose;
        }
        else
        {
            log.Warn("Failed to parse Dev tModLoader.dll, skipping dev version and purpose");
        }

        var path = aliasPropsFile ?? Path.Combine(cache.RootDirectory, alias_props_file);
        using var guard = CacheFiles.Acquire(path);

        var latest = ReadCachedVersions(cache.RootDirectory);
        if (latest.LastUpdated > cache.LastUpdated)
        {
            cache = latest;
        }

        var content = $"""
                       <!-- Auto-generated by tml-build; do not edit. -->
                       <!-- Regenerated on every `dotnet restore`. -->
                       <Project>
                           <PropertyGroup>
                               <TmlVersionStable>{(cache.StableVersion == ModLoaderVersion.Unknown ? "" : cache.StableVersion.ToString())}</TmlVersionStable>
                               <TmlVersionPreview>{(cache.PreviewVersion == ModLoaderVersion.Unknown ? "" : cache.PreviewVersion.ToString())}</TmlVersionPreview>
                               <TmlSteamTargetsPath>{SecurityElement.Escape(steamTargets)}</TmlSteamTargetsPath>
                               <TmlVersionSteam>{steamVersion ?? ""}</TmlVersionSteam>
                               <TmlPurposeSteam>{(steamPurpose.HasValue ? steamPurpose : "")}</TmlPurposeSteam>
                               <TmlDevTargetsPath>{SecurityElement.Escape(devTargets)}</TmlDevTargetsPath>
                               <TmlVersionDev>{devVersion}</TmlVersionDev>
                               <TmlPurposeDev>{(devPurpose.HasValue ? devPurpose : "")}</TmlPurposeDev>
                           </PropertyGroup>
                       </Project>
                       """;

        // Only overwrite if content actually changed to avoid spurious rebuilds
        // triggered by the file's last-write timestamp changing.
        if (File.Exists(path) && File.ReadAllText(path) == content)
        {
            return;
        }

        CacheFiles.Publish(path, x => File.WriteAllText(x, content));
    }

    private static VersionCache ResolveVersions(VersionCache cache)
    {
        var gh = new GitHubClient(new ProductHeaderValue("Tomat.TML.Build.Common", typeof(VersionManager).Assembly.GetName().Version!.ToString()));

        // Had issues before where Octokit fetched far too much data and
        // overloaded the API.
        var options = new ApiOptions { StartPage = 1, PageSize = 100, PageCount = 1 };
        IReadOnlyList<Release> releases;
        try
        {
            releases = gh.Repository.Release.GetAll("tModLoader", "tModLoader", options).GetAwaiter().GetResult();
        }
        catch (ApiException ex) when (cache.LastUpdated == DateTime.MinValue && (int)ex.StatusCode is 403 or 429)
        {
            // Need to account for instances where the API is inaccessible,
            // probably primarily cold caches on shared IPs but also if someone
            // is doing some weird local testing or if something goes wrong like
            // before.
            using var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("tml-build");
            var xml = client.GetStringAsync("https://github.com/tModLoader/tModLoader/releases.atom").GetAwaiter().GetResult();
            return FromReleaseFeed(cache, xml);
        }

        var recent = releases
                    .Where(x => !x.Draft)
                    .OrderByDescending(x => x.PublishedAt)
                    .Select(x => (x.TagName, x.Prerelease, Url: x.Assets.FirstOrDefault(a => a.Name == "tModLoader.zip")?.BrowserDownloadUrl))
                    .Where(x => x.Url is not null);
        return WithReleases(cache, recent);
    }

    internal static VersionCache FromReleaseFeed(VersionCache cache, string xml)
    {
        var atom = (XNamespace)"http://www.w3.org/2005/Atom";
        var entries = XDocument.Parse(xml).Elements(atom + "feed").Elements(atom + "entry");
        var releases = new List<(string, bool, string?)>();
        foreach (var entry in entries)
        {
            var title = entry.Element(atom + "title")?.Value ?? "";
            var preview = title.Contains("refs/heads/preview ");
            if (!preview && !title.Contains("refs/heads/stable "))
            {
                continue;
            }

            var tag = (string?)entry.Element(atom + "link")?.Attribute("href");
            if (tag is not null)
            {
                releases.Add((tag[(tag.LastIndexOf('/') + 1)..], preview, null));
            }
        }

        return WithReleases(cache, releases);
    }

    private static VersionCache WithReleases(VersionCache cache, IEnumerable<(string Tag, bool Preview, string? Url)> releases)
    {
        var stable = ModLoaderVersion.Unknown;
        var preview = ModLoaderVersion.Unknown;
        var recent = new List<VersionCache.Release>();
        foreach (var release in releases)
        {
            if (!ModLoaderVersion.TryParse(release.Tag, out var version) || version.Build < 0)
            {
                continue;
            }

            recent.Add(new VersionCache.Release(version, release.Url ?? cache.DownloadUrl(version)));

            if (release.Preview && preview == ModLoaderVersion.Unknown)
            {
                preview = version;
            }
            else if (!release.Preview && stable == ModLoaderVersion.Unknown)
            {
                stable = version;
            }
        }

        if (stable == ModLoaderVersion.Unknown || preview == ModLoaderVersion.Unknown)
        {
            throw new InvalidDataException("No usable stable or preview tModLoader.zip found in the latest releases");
        }

        var seen = new HashSet<ModLoaderVersion>(recent.Select(x => x.Version));
        recent.AddRange(cache.GitHubReleases.Where(x => seen.Add(x.Version)));
        return cache with
        {
            LastUpdated = DateTime.Now,
            StableVersion = stable,
            PreviewVersion = preview,
            GitHubReleases = recent,
        };
    }

    private static void WriteCache(VersionCache cache, string file)
    {
        using var fs = new FileStream(file, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);

        // LastUpdated
        {
            bw.Write(cache.LastUpdated.ToBinary());
        }

        // GitHubReleases
        {
            bw.Write(cache.GitHubReleases.Count);
            foreach (var release in cache.GitHubReleases)
            {
                bw.Write(release.Version.Major);
                bw.Write(release.Version.Minor);
                bw.Write(release.Version.Patch);
                bw.Write(release.Version.Build);
                bw.Write(release.DownloadUrl);
            }
        }

        // StableVersion
        {
            bw.Write(cache.StableVersion.Major);
            bw.Write(cache.StableVersion.Minor);
            bw.Write(cache.StableVersion.Patch);
            bw.Write(cache.StableVersion.Build);
        }

        // PreviewVersion
        {
            bw.Write(cache.PreviewVersion.Major);
            bw.Write(cache.PreviewVersion.Minor);
            bw.Write(cache.PreviewVersion.Patch);
            bw.Write(cache.PreviewVersion.Build);
        }
    }

    private static VersionCache ReadCache(string versionCacheDir)
    {
        var cachedVersionsPath = Path.Combine(versionCacheDir, cached_versions);

        using var fs = new FileStream(cachedVersionsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var br = new BinaryReader(fs);

        // LastUpdated
        var lastUpdated = DateTime.FromBinary(br.ReadInt64());

        // GitHubReleases
        var count = br.ReadInt32();
        if (count < 0)
        {
            throw new InvalidDataException("Invalid tModLoader version cache");
        }

        var gitHubReleases = new List<VersionCache.Release>(count);
        {
            for (var i = 0; i < gitHubReleases.Capacity; i++)
            {
                gitHubReleases.Add(
                    new VersionCache.Release(
                        new ModLoaderVersion(
                            br.ReadInt32(),
                            br.ReadInt32(),
                            br.ReadInt32(),
                            br.ReadInt32()
                        ),
                        br.ReadString()
                    )
                );
            }
        }

        // StableVersion
        var stableVersion = new ModLoaderVersion(
            br.ReadInt32(),
            br.ReadInt32(),
            br.ReadInt32(),
            br.ReadInt32()
        );

        // PreviewVersion
        var previewVersion = new ModLoaderVersion(
            br.ReadInt32(),
            br.ReadInt32(),
            br.ReadInt32(),
            br.ReadInt32()
        );

        return new VersionCache(
            versionCacheDir,
            lastUpdated,
            gitHubReleases,
            stableVersion,
            previewVersion,
            Platform.GetSteamGamePath("tModLoader"),
            Platform.GetSteamGamePath("tModLoaderDev")
        );
    }
}
