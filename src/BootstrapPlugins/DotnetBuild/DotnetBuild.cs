using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using log4net.Core;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;
using Terraria.ModLoader.Exceptions;

namespace Tomat.TML.Bootstrap.DotnetBuild;

public static class DotnetBuild
{
    public static void Run(
        string dotnetPath,
        string projectPath,
        string tmlVersion,
        string stagingDirectory,
        ModCompile.IBuildStatus status,
        string buildMessage
    )
    {
        var start = new ProcessStartInfo
        {
            FileName = dotnetPath,
            WorkingDirectory = Path.GetDirectoryName(projectPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // Taken from ModCompile::StartOnHost
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PRESSURE_VESSEL_RUNTIME")))
        {
            start.FileName = "steam-runtime-launch-client";
            start.ArgumentList.Add("--alongside-steam");
            start.ArgumentList.Add("--host");
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(dotnetPath);
        }

        start.ArgumentList.Add("build");
        start.ArgumentList.Add(projectPath);
        start.ArgumentList.Add("--configuration");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("--nologo");
        start.ArgumentList.Add("--tl:off"); // terminal logger
        start.ArgumentList.Add("-p:TmlVersion=" + tmlVersion);

        var env = start.Environment;
        {
            // Removing these variables is supposed to fix launching from Steam.
            // This is probably never a relevant case for us but doesn't seem to
            // hurt to have?
            env.Remove("DOTNET_ROLL_FORWARD");
            env.Remove("dotnet_dir");
            env.Remove("dotnet_version");
        }

        // Add dotnet to PATH for command.
        if (!OperatingSystem.IsWindows() && Path.GetDirectoryName(dotnetPath) is { Length: > 0 } bin)
        {
            env["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        }

        // Support staging so we don't invalidate a good .tmod file on build
        // failure.
        env["TmlBuildInGameDirectory"] = stagingDirectory;
        env["TmlBuildInGameProject"] = projectPath;
        if (env.TryGetValue("CustomAfterMicrosoftCommonTargets", out var previous))
        {
            env["_TmlPreviousCommonTargets"] = previous;
        }

        // Load some custom settings for tml-build projects when building
        // in-game.
        env["CustomAfterMicrosoftCommonTargets"] = Path.Combine(Path.GetDirectoryName(typeof(DotnetBuild).Assembly.Location)!, "InGameBuild.targets");

        status.LogCompilerLine($"dotnet build \"{projectPath}\" -c Release -p:TmlVersion={tmlVersion}", Level.Info);

        using var process = Process.Start(start) ?? throw new BuildException($"Could not start '{dotnetPath}'");

        const int max_summary_lines = 16;
        var diagnostics = new List<string>();
        var tail = new Queue<string>();

        var stdout = LogOutput(process.StandardOutput, Level.Info);
        var stderr = LogOutput(process.StandardError, Level.Warn);

        // TODO: What's a more reasonable wait?
        if (!process.WaitForExit(10 * 1000))
        {
            status.SetStatus($"{buildMessage} (dotnet build, PID {process.Id})");
            process.WaitForExit();
        }

        Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();

        if (process.ExitCode != 0)
        {
            var lines = (IEnumerable<string>)(diagnostics.Count > 0 ? diagnostics : tail);
            var summary = string.Join("\n", lines);
            {
                throw new BuildException($"dotnet build exited with code {process.ExitCode}.\n{summary}\nFull output: {Logging.LogPath}");
            }
        }

        return;

        // Only bother recording errors for relevant output.
        // TODO: We could use existing build message parsing infrastructure to
        //       improve this, maybe?
        async Task LogOutput(StreamReader reader, Level level)
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var error = line.Contains(": error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("error", StringComparison.OrdinalIgnoreCase);
                lock (diagnostics)
                {
                    status.LogCompilerLine(line, error ? Level.Error : level);
                    if (error && diagnostics.Count < max_summary_lines && !diagnostics.Contains(line))
                    {
                        diagnostics.Add(line);
                    }

                    tail.Enqueue(line);
                    if (tail.Count > max_summary_lines)
                    {
                        tail.Dequeue();
                    }
                }
            }
        }
    }
}
