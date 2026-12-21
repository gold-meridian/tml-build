using System;
using System.IO;
using Tomat.Parsing.Diagnostics;

namespace Tomat.TML.Build.Common.Assets.Localization;

/// <summary>
///     Validates <c>.hjson</c> files.
/// </summary>
public static class HjsonValidator
{
    public static void GetNearestErrorInHjsonFile(string filePath, DiagnosticsCollection diagnostics)
    {
        LocalizationError? error;
        try
        {
            LocalizationHjson.Parse(File.ReadAllText(filePath), out error);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = new LocalizationError(e.Message);
        }

        if (error is null)
        {
            return;
        }

        diagnostics.Add(
            ReportableDiagnostic.Error(
                origin: filePath,
                location: error.Line > 0
                    ? DiagnosticLocation.FromLineWithColumn(error.Line, error.Column)
                    : DiagnosticLocation.NO_LOCATION,
                code: "HJSON",
                message: error.Message
            )
        );
    }
}
