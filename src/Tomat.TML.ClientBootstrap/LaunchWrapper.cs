using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using log4net;
using MonoMod.Cil;
using Terraria;
using Terraria.ModLoader;
using Tomat.TML.ClientBootstrap.Features;
using Tomat.TML.ClientBootstrap.Features.AssetHotReloading;
using Tomat.TML.ClientBootstrap.Framework;

namespace Tomat.TML.ClientBootstrap;

internal static class LaunchWrapper
{
    private static readonly HookManager logging_hooks = new();
    private static readonly HookManager startup_hooks = new();
    public static ILog Logger { get; } = LogManager.GetLogger("Tomat.TML.ClientBootstrap");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PatchAndRun(LaunchContext ctx)
    {
        var args = (List<string>)["-console", .. ctx.GameLaunchArguments];
        if (ctx.LaunchMode is LaunchMode.Server)
        {
            args.Add("-server");
        }

        InitializeLogging(
            ctx.LaunchMode is LaunchMode.Client ? Logging.LogFile.Client : Logging.LogFile.Server,
            args.Prepend(Path.Combine(ctx.GameDirectory, ctx.GameBinaryName)).ToArray()
        );

        Logger.Info("This tModLoader instance is being launched using Tomat.TML.ClientBootstrap.");
        Logger.Info($"The following features are enabled: {string.Join(", ", ctx.RequestedFeatures)}");
        Logger.Info($"Mode: {ctx.LaunchMode}, mod name: {ctx.RequestedModName ?? "<null>"}");
        Logger.Info("Please be aware any issues encountered with tModLoader may be a resulted of these modifications.");

        var plugins = new PluginRepository(
            (message, exception) =>
            {
                if (exception is null)
                {
                    Logger.Warn(message);
                }
                else
                {
                    Console.Error.WriteLine(message);
                    Logger.Error(message, exception);
                }
            }
        );

        plugins.AddPlugin(new Lolxd87SplashSkipPlugin());
        plugins.AddPlugin(new PpebNetCoreDbgPlugin());
        plugins.AddPlugin(new TomatAssetHotReloadingPlugin());
        plugins.AddPlugin(new TomatEnableModPlugin());
        plugins.AddPlugin(new TomatEnvironmentModListPlugin());

        if (ctx.PluginManifest is not null)
        {
            if (Environment.GetEnvironmentVariable("TML_BUILD_DISABLE_BOOTSTRAP_PLUGINS") == "1")
            {
                Logger.Warn("Skipping external plugins because TML_BUILD_DISABLE_BOOTSTRAP_PLUGINS is set.");
            }
            else
            {
                plugins.AddPluginsFromManifest(ctx.PluginManifest);
            }
        }

        plugins.Load(ctx);

        var patches = Task.Run(
            () =>
            {
                var time = Stopwatch.StartNew();
                {
                    plugins.ApplyPatches();
                }
                Logger.Info($"Total patch time: {time.Elapsed:g}");
            }
        );

        startup_hooks.Add(
            typeof(Main).GetMethod("LoadContent", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!,
            (Action<Main> orig, Main self) =>
            {
                patches.GetAwaiter().GetResult();
                plugins.LoadContent();
                orig(self);
            }
        );
        startup_hooks.Apply(inParallel: false);

        if (typeof(ModLoader).Assembly.EntryPoint is not { } entryPoint)
        {
            throw new InvalidOperationException("Cannot launch tML, no entrypoint found!");
        }

        entryPoint.Invoke(null, [args.ToArray()]);
    }

    /// <summary>
    ///     Early-initializes tModLoader's logging routine and then stubs it to
    ///     not do anything during normal execution.
    /// </summary>
    private static void InitializeLogging(Logging.LogFile logFile, string[] launchArgs)
    {
        Logging.LegacyCleanups();

        Utils.TryCreatingDirectory(Logging.LogDir);

        try
        {
            Logging.InitLogPaths(logFile);
            Logging.ConfigureAppenders(logFile);
            Logging.TryUpdatingFileCreationDate(Logging.LogPath);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Failed to early-load logging: {e}");
        }

        Logger.Info("Early-load logging initialization complete, this should be the first message you see.");
        Logger.Info("Attempting to patch the existing logging initialization routine...");

        try
        {
            logging_hooks.Modify(
                typeof(Logging).GetMethod(nameof(Logging.Init), BindingFlags.NonPublic | BindingFlags.Static)!,
                il =>
                {
                    // Cancel out execution of init because we handle it early.
                    var c = new ILCursor(il);
                    c.EmitRet();
                }
            );

            // Patch the visible arguments to reflect what is actually given to
            // the game.
            logging_hooks.Add(
                typeof(Environment).GetMethod(nameof(Environment.GetCommandLineArgs), BindingFlags.Public | BindingFlags.Static)!,
                () => launchArgs
            );

            logging_hooks.Apply(inParallel: false);
        }
        catch (Exception e)
        {
            Logger.Error($"Failed to patch log initialization, this is bad!\n{e}");
        }

        Logger.Info("Successfully patched!");
    }
}
