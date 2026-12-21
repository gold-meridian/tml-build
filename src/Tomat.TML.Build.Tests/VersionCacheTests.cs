using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using NUnit.Framework;
using Tomat.TML.Build.Common;
using Tomat.TML.Build.Common.Shared;

namespace Tomat.TML.Build.Tests;

[TestFixture]
public class VersionCacheTests
{
    private string root = null!;
    private static readonly ModLoaderVersion stable = new(2026, 9, 3, 1);
    private static readonly ModLoaderVersion preview = new(2026, 10, 2, 0);

    [SetUp]
    public void SetUp()
    {
        root = Directory.CreateTempSubdirectory().FullName;
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(root, true);
    }

    [TestCase("steam")]
    [TestCase("dev")]
    [TestCase("2026.9.3.1")]
    public void LocalAndPinnedVersionsSkipReleaseLookup(string version)
    {
        var cache = VersionManager.ReadOrCreateVersionCache(root, version);
        Assert.Multiple(
            () =>
            {
                Assert.That(cache.GitHubReleases, Is.Empty);
                Assert.That(Directory.GetFiles(root), Is.Empty);
                Assert.That(cache.DownloadUrl(stable), Is.EqualTo("https://github.com/tModLoader/tModLoader/releases/download/v2026.09.3.1/tModLoader.zip"));
            }
        );
    }

    [Test]
    public void PublicFeedUsesOnlyExplicitStableAndPreviewBranches()
    {
        var cache = VersionManager.FromReleaseFeed(
            VersionManager.ReadCachedVersions(root),
            """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><title>v2026.11.1.1</title><link href="https://github.com/tModLoader/tModLoader/releases/tag/v2026.11.1.1"/></entry>
              <entry><title>1.4.4-refs/heads/preview Version Update: v2026.10.2.0</title><link href="https://github.com/tModLoader/tModLoader/releases/tag/v2026.10.2.0"/></entry>
              <entry><title>1.4.4-refs/heads/stable Version Update: v2026.09.3.1</title><link href="https://github.com/tModLoader/tModLoader/releases/tag/v2026.09.3.1"/></entry>
            </feed>
            """
        );
        Assert.Multiple(
            () =>
            {
                Assert.That(cache.StableVersion, Is.EqualTo(stable));
                Assert.That(cache.PreviewVersion, Is.EqualTo(preview));
                Assert.That(cache.GitHubReleases, Has.Count.EqualTo(2));
            }
        );
    }

    [Test]
    public void PartialFeedUpdatesStableAndPreservesKnownPreview()
    {
        var cache = VersionManager.FromReleaseFeed(
            LocalCache() with { PreviewVersion = preview },
            """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><title>1.4.4-refs/heads/stable Version Update: v2026.09.3.1</title><link href="https://github.com/tModLoader/tModLoader/releases/tag/v2026.09.3.1"/></entry>
            </feed>
            """
        );

        Assert.Multiple(
            () =>
            {
                Assert.That(cache.StableVersion, Is.EqualTo(stable));
                Assert.That(cache.PreviewVersion, Is.EqualTo(preview));
            }
        );
    }

    [Test]
    public void FutureTimestampAndInvalidRetryCannotBlockRefresh()
    {
        var cache = LocalCache();
        VersionManager.RefreshCache(
            ref cache,
            null,
            null,
            old => old with { LastUpdated = DateTime.UtcNow.AddDays(3), StableVersion = stable, PreviewVersion = preview }
        );
        File.WriteAllText(Path.Combine(root, "cached_versions.retry"), long.MaxValue.ToString());

        var refreshed = VersionManager.RefreshCache(
            ref cache,
            TimeSpan.FromHours(1),
            null,
            old => old with { LastUpdated = DateTime.UtcNow }
        );

        Assert.Multiple(
            () =>
            {
                Assert.That(refreshed, Is.True);
                Assert.That(File.Exists(Path.Combine(root, "cached_versions.retry")), Is.False);
            }
        );
    }

    [Test]
    public void InvalidReleaseCountDiscardsCache()
    {
        using (var writer = new BinaryWriter(File.Create(Path.Combine(root, "cached_versions"))))
        {
            writer.Write(DateTime.UtcNow.ToBinary());
            writer.Write(int.MaxValue);
        }

        Assert.That(VersionManager.ReadCachedVersions(root).LastUpdated, Is.EqualTo(DateTime.MinValue));
    }

    [Test]
    public void NegativeVersionComponentDiscardsCache()
    {
        var cache = LocalCache();
        VersionManager.RefreshCache(
            ref cache,
            null,
            null,
            old => old with { LastUpdated = DateTime.UtcNow, StableVersion = stable with { Build = -1 } }
        );

        Assert.That(VersionManager.ReadCachedVersions(root).LastUpdated, Is.EqualTo(DateTime.MinValue));
    }

    [TestCase("tModLoader.dll", "")]
    [TestCase("tModLoader.dll", "broken")]
    [TestCase("tMLMod.targets", "")]
    [TestCase("tMLMod.targets", "<Project>")]
    [TestCase("tMLMod.targets", "<Other/>")]
    public void DamagedFileInvalidatesInstallation(string file, string content)
    {
        var cache = LocalCache();
        var path = Path.Combine(cache.ExtractDir, stable.ToString());
        Directory.CreateDirectory(path);
        CopyAssembly(path);
        File.WriteAllText(Path.Combine(path, "tMLMod.targets"), "<Project/>");
        File.WriteAllText(Path.Combine(path, file), content);

        Assert.That(cache.IsVersionExtracted(stable), Is.False);
    }

    [Test]
    [Platform("Win")]
    public void NativeImageDoesNotCountAsAGameAssembly()
    {
        var cache = LocalCache();
        var path = Path.Combine(cache.ExtractDir, stable.ToString());
        Directory.CreateDirectory(path);
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), Path.Combine(path, "tModLoader.dll"));
        File.WriteAllText(Path.Combine(path, "tMLMod.targets"), "<Project/>");

        Assert.That(cache.IsVersionExtracted(stable), Is.False);
    }

    [Test]
    public void ParallelColdRefreshFetchesOnceAndRecoversTruncatedCache()
    {
        File.WriteAllBytes(Path.Combine(root, "cached_versions"), [1, 2]);
        var calls = 0;
        Parallel.For(
            0,
            12,
            _ =>
            {
                var cache = VersionManager.ReadCachedVersions(root);
                VersionManager.RefreshCache(
                    ref cache,
                    TimeSpan.FromDays(1),
                    null,
                    old =>
                    {
                        Interlocked.Increment(ref calls);
                        return old with { LastUpdated = DateTime.Now, StableVersion = stable, PreviewVersion = preview };
                    }
                );

                Assert.That(cache.StableVersion, Is.EqualTo(stable));
            }
        );

        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void FailedRefreshRetainsLastSuccessAndBacksOffAcrossReaders()
    {
        var cache = VersionManager.ReadCachedVersions(root);
        var updated = DateTime.Now.AddDays(-2);

        VersionManager.RefreshCache(
            ref cache,
            null,
            null,
            x => x with { LastUpdated = updated, StableVersion = stable }
        );

        var requests = 0;
        for (var i = 0; i < 3; i++)
        {
            cache = VersionManager.ReadCachedVersions(root);
            var result = VersionManager.RefreshCache(
                ref cache,
                TimeSpan.FromDays(1),
                null,
                _ =>
                {
                    requests++;
                    throw new HttpRequestException("rate limited");
                }
            );
            Assert.Multiple(
                () =>
                {
                    Assert.That(result, Is.False);
                    Assert.That(cache.LastUpdated, Is.EqualTo(updated));
                    Assert.That(cache.StableVersion, Is.EqualTo(stable));
                }
            );
        }

        Assert.That(requests, Is.EqualTo(1));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task RestoreReusesExtractedVersionWithoutGeneratingPackages(bool legacy, bool nested)
    {
        var cache = LocalCache();
        var path = Path.Combine(legacy ? root : cache.ExtractDir, stable.ToString());
        if (nested)
        {
            path = Path.Combine(path, "Build");
        }

        Directory.CreateDirectory(path);
        await File.WriteAllTextAsync(Path.Combine(path, "tMLMod.targets"), "<Project/>");
        Assert.That(cache.IsVersionExtracted(stable), Is.False);

        CopyAssembly(path);
        var resolved = await VersionManager.EnsureVersionReadyAsync(logger, cache, "v2026.09.3.1");

        Assert.Multiple(
            () =>
            {
                Assert.That(resolved, Is.EqualTo(stable));
                Assert.That(cache.GetVersionExtractDir(stable), Is.EqualTo(path));
                Assert.That(cache.GetTargetsPath(stable), Is.EqualTo(Path.Combine(path, "tMLMod.targets")));
                Assert.That(Directory.Exists(Path.Combine(root, "feed")), Is.False);
                Assert.That(File.Exists(Path.Combine(root, "cached_versions")), Is.False);
            }
        );
    }

    [Test]
    public async Task NewLayoutTakesPrecedenceOnlyWhenComplete()
    {
        var cache = LocalCache();
        var current = Path.Combine(cache.ExtractDir, stable.ToString());
        var legacy = Path.Combine(root, stable.ToString());
        Directory.CreateDirectory(current);
        Directory.CreateDirectory(legacy);

        await File.WriteAllTextAsync(Path.Combine(legacy, "tMLMod.targets"), "<Project/>");
        CopyAssembly(legacy);
        await File.WriteAllTextAsync(Path.Combine(current, "tMLMod.targets"), "<Project/>");
        Assert.That(cache.GetVersionExtractDir(stable), Is.EqualTo(legacy));

        await File.WriteAllTextAsync(Path.Combine(current, "tModLoader.dll"), "broken");
        await VersionManager.EnsureVersionReadyAsync(logger, cache, stable.ToString());
        Assert.That(cache.GetTargetsPath(stable), Is.EqualTo(Path.Combine(legacy, "tMLMod.targets")));

        CopyAssembly(current);
        Assert.That(cache.GetVersionExtractDir(stable), Is.EqualTo(current));
    }

    [Test]
    public void OlderLocalProjectCannotClearNewAliasesOrTouchUnchangedFile()
    {
        var old = LocalCache();
        var current = old;
        VersionManager.RefreshCache(
            ref current,
            null,
            null,
            cache =>
                cache with { LastUpdated = DateTime.Now, StableVersion = stable, PreviewVersion = preview }
        );
        VersionManager.WriteAliasProps(logger, current with { SteamPath = null, DevPath = null });
        File.SetLastWriteTimeUtc(AliasPath, DateTime.UtcNow.AddHours(-1));
        var stamp = File.GetLastWriteTimeUtc(AliasPath);

        VersionManager.WriteAliasProps(logger, old);

        Assert.Multiple(
            () =>
            {
                Assert.That(ReadStableAlias(), Is.EqualTo(stable.ToString()));
                Assert.That(File.GetLastWriteTimeUtc(AliasPath), Is.EqualTo(stamp));
            }
        );
    }

    [Test]
    [Platform("Win")]
    public async Task AliasPublicationWaitsForAnOpenImport()
    {
        var cache = LocalCache();
        VersionManager.WriteAliasProps(logger, cache);

        Task writer;
        await using (File.Open(AliasPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            writer = Task.Run(() => VersionManager.WriteAliasProps(logger, cache with { StableVersion = stable }));
            Assert.That(
                SpinWait.SpinUntil(
                    () => writer.IsCompleted || Directory.GetFiles(root, "*.tmp").Length != 0,
                    TimeSpan.FromSeconds(3)
                ),
                Is.True
            );

            await Task.Delay(100);
            Assert.That(writer.IsCompletedSuccessfully, Is.False);
        }

        await writer;
        Assert.That(ReadStableAlias(), Is.EqualTo(stable.ToString()));
    }

    [Test]
    public void ConcurrentAliasReadersAlwaysSeeCompleteXml()
    {
        var cache = LocalCache();
        VersionManager.WriteAliasProps(logger, cache with { StableVersion = stable });
        Parallel.For(
            0,
            60,
            i =>
            {
                var version = i % 2 == 0 ? stable : preview;
                VersionManager.WriteAliasProps(logger, cache with { StableVersion = version });
                Assert.That(ReadStableAlias(), Is.AnyOf(stable.ToString(), preview.ToString()));
            }
        );
        Assert.That(Directory.GetFiles(root, "*.tmp"), Is.Empty);
    }

    [Test]
    public async Task AliasPublicationKeepsTheFileReadableDuringReplacement()
    {
        var cache = LocalCache();
        VersionManager.WriteAliasProps(logger, cache with { StableVersion = stable });

        using var done = new CancellationTokenSource();
        var reader = Task.Run(
            () =>
            {
                while (!done.IsCancellationRequested)
                {
                    Assert.That(ReadStableAlias(), Is.AnyOf(stable.ToString(), preview.ToString()));
                    Thread.SpinWait(1000);
                }
            }
        );

        try
        {
            for (var i = 0; i < 30; i++)
            {
                VersionManager.WriteAliasProps(logger, cache with { StableVersion = i % 2 == 0 ? preview : stable });
            }
        }
        finally
        {
            await done.CancelAsync();
            await reader;
        }
    }

    private string AliasPath => Path.Combine(root, "version-aliases.props");

    private string ReadStableAlias()
    {
        return XDocument.Load(AliasPath).Root!.Element("PropertyGroup")!.Element("TmlVersionStable")!.Value;
    }

    private static void CopyAssembly(string directory)
    {
        File.Copy(typeof(VersionCacheTests).Assembly.Location, Path.Combine(directory, "tModLoader.dll"), overwrite: true);
    }

    private VersionCache LocalCache()
    {
        return VersionManager.ReadCachedVersions(root) with { SteamPath = null, DevPath = null };
    }

    private static readonly ILogWrapper logger = new TestLogger();

    private sealed class TestLogger : ILogWrapper
    {
        public void Info(string message) { }

        public void Warn(string message) { }

        public void Error(string message)
        {
            Assert.Fail(message);
        }
    }
}
