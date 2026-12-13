using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Tomat.TML.Build.Common;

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

    [Test]
    public async Task ConcurrentPackagingPublishesOneCompleteArchive()
    {
        var cache = VersionManager.ReadCachedVersions(root);
        var path = cache.GetVersionExtractDir(stable);
        Directory.CreateDirectory(path);

        Assert.That(cache.IsVersionExtracted(stable), Is.False);

        await File.WriteAllTextAsync(Path.Combine(path, "tMLMod.targets"), "<Project/>");
        await File.WriteAllTextAsync(Path.Combine(path, "tModLoader.dll"), "test assembly");

        await Parallel.ForAsync(0, 10, async (_, _) => await cache.EnsureVersionPackagedAsync(stable));
        using var zip = ZipFile.OpenRead(cache.GetNupkgPath(stable));
        Assert.Multiple(
            () =>
            {
                Assert.That(zip.GetEntry("lib/net8.0/tModLoader.dll"), Is.Not.Null);
                Assert.That(zip.GetEntry("build/tModLoader.targets"), Is.Not.Null);
                Assert.That(Directory.GetFiles(cache.FeedDir, "*.tmp"), Is.Empty);
            }
        );
    }
}
