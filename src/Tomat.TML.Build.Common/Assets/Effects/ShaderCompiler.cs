using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Tomat.Parsing.Diagnostics;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.Common.Assets.Effects;

public static class ShaderCompiler
{
    private const string COMMON_OPTIONS = "/T fx_2_0 /D FX=1 /nologo";
    internal const string OPTIONS = COMMON_OPTIONS + " /O3 /Op";
    internal const string FALLBACK_OPTIONS = COMMON_OPTIONS + " /O1";

    public static void CompileShaders(
        string? nativesDir,
        IEnumerable<string> paths,
        DiagnosticsCollection diagnostics,
        string baseIntermediateOutputPath = "obj"
    )
    {
        var compiler = string.IsNullOrEmpty(nativesDir) ? null : Path.Combine(nativesDir, "fxc.exe");
        var useWine = !RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        foreach (var path in paths)
        {
            if (compiler is null || !File.Exists(compiler))
            {
                diagnostics.AddError(
                    origin: path,
                    location: DiagnosticLocation.NO_LOCATION,
                    code: "SHADERC",
                    message: compiler is null ? "Natives directory is not set" : $"Could not find fxc.exe: {compiler}"
                );
                return;
            }

            try
            {
                CompileShader(useWine ? compiler : "", useWine ? "wine" : compiler, path, diagnostics, baseIntermediateOutputPath);
            }
            catch (Win32Exception ex)
            {
                diagnostics.AddError(
                    origin: path,
                    location: DiagnosticLocation.NO_LOCATION,
                    code: "SHADERC",
                    message: useWine ? $"Could not launch WINE.  Check that wine and winepath are installed. {ex.Message}" : ex.Message
                );
                return;
            }
        }
    }

    private static void CompileShader(
        string fxcExePath,
        string fxcExe,
        string filePath,
        DiagnosticsCollection diagnostics,
        string baseIntermediateOutputPath = "obj"
    )
    {
        var output = Path.ChangeExtension(filePath, ".fxc");
        using var cache = ShaderCache.Open(baseIntermediateOutputPath, output);
        var inputs = CPreprocessor.GetInputHash(filePath);

        if (ShaderCache.IsCurrent(cache, inputs, output))
        {
            return;
        }

        byte[]? digest = null;
        CacheFiles.PublishIfSuccessful(
            output,
            file =>
            {
                var messages = new DiagnosticsCollection();
                {
                    RunCompiler(fxcExePath, fxcExe, filePath, file, OPTIONS, messages);
                }

                // Try again with fewer optimizations in hopes of going under
                // the instruction limit.
                if (messages.Any(x => x.Code == "X5608"))
                {
                    messages = [];
                    {
                        RunCompiler(fxcExePath, fxcExe, filePath, file, FALLBACK_OPTIONS, messages);
                    }
                }

                diagnostics.AddRange(messages);

                if (messages.HasErrors)
                {
                    return false;
                }

                if (inputs is not null && CPreprocessor.GetInputHash(filePath) is { } current && inputs.SequenceEqual(current))
                {
                    digest = ShaderCache.HashFile(file);
                }

                return true;
            }
        );

        if (inputs is not null && digest is not null)
        {
            ShaderCache.Record(cache, inputs, digest);
        }
    }

    private static void RunCompiler(
        string fxcExePath,
        string fxcExe,
        string filePath,
        string fxcOutput,
        string options,
        DiagnosticsCollection diagnostics
    )
    {
        var compiler = string.IsNullOrEmpty(fxcExePath) ? "" : $"\"{fxcExePath}\" ";
        var source = CheckLinuxPathConversion(filePath, diagnostics);
        var output = CheckLinuxPathConversion(fxcOutput, diagnostics);
        if (source is null || output is null)
        {
            return;
        }

        var pInfo = new ProcessStartInfo
        {
            FileName = fxcExe,
            Arguments = $"{compiler}{options} \"{source}\" /Fo \"{output}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            const string overrides_key = "WINEDLLOVERRIDES";
            const string d3d_override = "d3dcompiler_47=n";

            if (!pInfo.Environment.TryGetValue(overrides_key, out var overrides) || string.IsNullOrEmpty(overrides))
            {
                overrides = d3d_override;
            }
            else
            {
                overrides += ";" + d3d_override;
            }

            pInfo.Environment[overrides_key] = overrides;
        }

        using var process = new Process();
        process.StartInfo = pInfo;

        var errors = new DiagnosticsCollection();
        process.OutputDataReceived += (_, e) => LogMessage(e.Data, filePath, diagnostics);
        process.ErrorDataReceived += (_, e) => LogErrorOrWarning(e.Data, filePath, errors);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        diagnostics.AddRange(errors);

        if (process.ExitCode == 0 || (process.ExitCode == -1 && RuntimeInformation.IsOSPlatform(OSPlatform.Linux)))
        {
            if (!File.Exists(fxcOutput) || new FileInfo(fxcOutput).Length == 0)
            {
                diagnostics.AddError(
                    origin: filePath,
                    location: DiagnosticLocation.NO_LOCATION,
                    code: "SHADERC",
                    message: $"fxc.exe did not produce a compiled shader at '{fxcOutput}'"
                );
            }

            return;
        }

        diagnostics.AddError(
            origin: filePath,
            location: DiagnosticLocation.NO_LOCATION,
            code: "SHADERC",
            message: $"fxc.exe exited with code {process.ExitCode}"
        );
        return;

        static string? CheckLinuxPathConversion(string str, DiagnosticsCollection diagnostics)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return str;
            }

            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "winepath",
                Arguments = $"--windows \"{str.Replace("\"", "\\\"")}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            process.Start();

            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            var message = error.GetAwaiter().GetResult().Trim();
            if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
            {
                return output.TrimEnd('\r', '\n');
            }

            diagnostics.AddError(
                origin: "Shader compiler (WINEPATH)",
                location: DiagnosticLocation.NO_LOCATION,
                code: "SHADERC",
                message: string.IsNullOrEmpty(message) ? $"winepath could not convert '{str}'" : message
            );
            return null;
        }
    }

    private static void LogMessage(string? message, string filePath, DiagnosticsCollection diagnostics)
    {
        if (string.IsNullOrWhiteSpace(message) || message is null)
        {
            return;
        }

        if (IsMessageIgnorable(message))
        {
            return;
        }

        var diag = CanonicalError.Parse(message);
        if (!diag.HasValue)
        {
            diag = new ReportableDiagnostic(
                Origin: filePath,
                Location: DiagnosticLocation.NO_LOCATION,
                Subcategory: null,
                Category: DiagnosticKind.MessageNormal,
                Code: "SHADERC",
                HelpKeyword: null,
                HelpLink: null,
                Message: message
            );
        }
        else if (string.IsNullOrWhiteSpace(diag.Value.Origin))
        {
            diag = diag.Value with { Origin = filePath };
        }

        diagnostics.Add(diag.Value);
    }

    private static void LogErrorOrWarning(string? message, string filePath, DiagnosticsCollection diagnostics)
    {
        if (string.IsNullOrWhiteSpace(message) || message is null)
        {
            return;
        }

        if (IsMessageIgnorable(message))
        {
            return;
        }

        var diag = CanonicalError.Parse(message);
        if (diag.HasValue)
        {
            if (string.IsNullOrWhiteSpace(diag.Value.Origin))
            {
                diag = diag.Value with { Origin = filePath };
            }

            diagnostics.Add(diag.Value);
            return;
        }

        // TODO: Do these all parse correctly now?
        /*
        if (message.StartsWith("warning "))
        {
            Console.WriteLine($"{filePath}: {message}");
            return;
        }

        if (message.Contains(": warning "))
        {
            Console.WriteLine(message);
            return;
        }

        if (message.StartsWith("error "))
        {
            Console.Error.WriteLine($"{filePath}: {message}");
            return;
        }

        if (message.Contains(": error "))
        {
            Console.Error.WriteLine(message);
            return;
        }
        */

        diagnostics.AddError(
            origin: filePath,
            location: DiagnosticLocation.NO_LOCATION,
            code: "SHADERC",
            message: message
        );
    }

    private static bool IsMessageIgnorable(string message)
    {
        // Ignore warning X4717 "Effects deprecated for D3DCompiler_47"
        if (message.Contains("X4717") && message.Contains("Effects deprecated for D3DCompiler_47"))
        {
            return true;
        }

        if (message.Contains("fixme"))
        {
            return true;
        }

        // Ignore annoying startup messages about copyright.
        if (message.StartsWith("Microsoft (R)") || message.StartsWith("Copyright (C)"))
        {
            return true;
        }

        // Ignore save success messages.
        if (message.StartsWith("compilation object save succeeded"))
        {
            return true;
        }

        return false;
    }
}
