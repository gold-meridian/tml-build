using Microsoft.Build.Framework;
using Tomat.Parsing.Diagnostics;
using Tomat.TML.Build.Common.Assets.Effects;

namespace Tomat.TML.Build.MSBuild.Tasks;

public sealed class CompileShadersTask : BaseTask
{
    [Required]
    public required string[] CompilationUnits { get; set; } = [];

    [Required]
    public required string NativesDir { get; set; } = string.Empty;

    [Required]
    public required string ProjectDirectory { get; set; }

    protected override bool Run()
    {
        var diagnostics = new DiagnosticsCollection();
        var paths = Utilities.PrependDirectoryToUnrootedPaths(CompilationUnits, ProjectDirectory);
        {
            ShaderCompiler.CompileShaders(NativesDir, paths, diagnostics);
        }
        return Log.ReportDiagnostics(diagnostics);
    }
}
