using System.IO;
using NUnit.Framework;
using Tomat.TML.ClientBootstrap.Features.AssetHotReloading;

namespace Tomat.TML.Build.Tests;

[TestFixture]
public static class HotAssetChangeTests
{
    [TestCase("/home/username/ModSources/ExampleMod/", "Assets/Effects/Shader.fx")]
    [TestCase(@"C:\Mod Sources\ExampleMod", @"Assets\Effects\Shader.hlsl")]
    [TestCase(@"\\server\share\ExampleMod", @"Assets\Effects\Shader.fx")]
    public static void ShaderPathKeepsWatcherRoot(string directory, string name)
    {
        var args = new FileSystemEventArgs(WatcherChangeTypes.Changed, directory, name);
        var change = new HotAssetChange(args);

        Assert.Multiple(
            () =>
            {
                Assert.That(change.IsIgnored, Is.False);
                Assert.That(change.AssetName, Is.EqualTo("Assets/Effects/Shader" + Path.GetExtension(name)));
                Assert.That(change.FullPath, Is.EqualTo(args.FullPath).And.StartsWith(directory));
                Assert.That(Path.ChangeExtension(change.FullPath, ".fxc"), Does.StartWith(directory));
            }
        );
    }

    [Test]
    public static void RenameUsesNewFileAndRelativeAssetNames()
    {
        var args = new RenamedEventArgs(WatcherChangeTypes.Renamed, "/home/mod", @"Effects\New.fx", @"Effects\Old.fx");
        var change = new HotAssetChange(args);

        Assert.That(change.FullPath, Is.EqualTo(args.FullPath));
        Assert.That(change.AssetName, Is.EqualTo("Effects/New.fx"));
        Assert.That(change.OldAssetName, Is.EqualTo("Effects/Old.fx"));
    }

    [TestCase(@"bin\Debug\Generated.fx")]
    [TestCase("obj/Generated.fx")]
    [TestCase(".hidden.fx")]
    public static void IgnoreRulesUseRelativeNames(string name)
    {
        var change = new HotAssetChange(new FileSystemEventArgs(WatcherChangeTypes.Created, "/home/mod", name));
        Assert.That(change.IsIgnored, Is.True);
    }
}
