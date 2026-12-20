using System;
using Microsoft.CodeAnalysis;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

internal sealed class AssetExtensions(SourceProductionContext output)
{
    private static readonly DiagnosticDescriptor failure = new(
        "ASSETGEN001",
        "Asset generator failed",
        "{0}: {1}",
        "tml-build",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public void Report(IAssetGenerator generator, AssetPath path, Exception error)
    {
        output.ReportDiagnostic(
            Diagnostic.Create(
                failure,
                Location.None,
                $"{generator.GetType().FullName} ({path.RelativeOrFullPath})",
                error.GetBaseException().Message
            )
        );
    }
}
