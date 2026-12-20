using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tomat.Parsing.Diagnostics;

namespace Tomat.Files.Tmod;

partial class BuildProperties
{
    public static BuildProperties ReadBuildInfo(string buildFile, out DiagnosticsCollection diagnostics)
    {
        var properties = new BuildProperties();

        diagnostics = [];

        var lines = File.ReadAllLines(buildFile);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            // Divergence from tML: trim lines.
            line = line.Trim();

            // Divergence from tML: explicitly treat lines starting with '#' as
            //                      a comment.
            if (line.StartsWith("#"))
            {
                continue;
            }

            var split = line.IndexOf('=');
            if (split == -1)
            {
                diagnostics.AddError(
                    origin: buildFile,
                    location: DiagnosticLocation.FromLine(i).WithZeroIndexedLines(),
                    code: "BUILDTXT",
                    message: $"Found property with no value: {line}"
                );
                continue;
            }

            var property = line[..split].Trim();
            var value = line[(split + 1)..].Trim();
            if (value.Length == 0)
            {
                diagnostics.AddError(
                    origin: buildFile,
                    location: DiagnosticLocation.FromLineWithColumn(i, split).WithZeroIndexedLines(),
                    code: "BUILDTXT",
                    message: $"Found property with no value: {property}"
                );
                continue;
            }

            ProcessProperty(properties, property, value, diagnostics, buildFile, i);
        }

        foreach (var duplicate in properties.GetReferenceNames(true).GroupBy(x => x).Where(x => x.Count() > 1))
        {
            diagnostics.AddError(
                origin: buildFile,
                location: DiagnosticLocation.NO_LOCATION,
                code: "BUILDTXT",
                message: $"Duplicate mod or weak reference: {duplicate.Key}"
            );
        }

        properties.SortAfter = GetDistinctRefs();

        return properties;

        // Adds (mod|weak)References that are not in sortBefore to sortAfter
        string[] GetDistinctRefs()
        {
            return properties.GetReferenceNames(true)
                             .Where(dep => !properties.SortBefore.Contains(dep))
                             .Concat(properties.SortAfter).Distinct().ToArray();
        }
    }

    private static void ProcessProperty(BuildProperties properties, string property, string value, DiagnosticsCollection diagnostics, string path, int line)
    {
        switch (property)
        {
            case "dllReferences":
                properties.DllReferences = ReadList(value).ToList();
                break;

            case "modReferences":
                var modRefs = ReadList(value);
                var modReferences = new List<ModReference>();
                foreach (var modRef in modRefs)
                {
                    try
                    {
                        modReferences.Add(ModReference.Parse(modRef));
                    }
                    catch (Exception e)
                    {
                        diagnostics.AddError(
                            origin: path,
                            location: DiagnosticLocation.FromLine(line).WithZeroIndexedLines(),
                            code: "BUILDTXT",
                            message: "Failed to parse mod reference: " + e.Message
                        );
                    }
                }

                properties.ModReferences = modReferences;
                break;

            case "weakReferences":
                var weakRefs = ReadList(value);
                var weakReferences = new List<ModReference>();
                foreach (var weakRef in weakRefs)
                {
                    try
                    {
                        weakReferences.Add(ModReference.Parse(weakRef));
                    }
                    catch (Exception e)
                    {
                        diagnostics.AddError(
                            origin: path,
                            location: DiagnosticLocation.FromLine(line).WithZeroIndexedLines(),
                            code: "BUILDTXT",
                            message: "Failed to parse weak reference: " + e.Message
                        );
                    }
                }

                properties.WeakReferences = weakReferences;
                break;

            case "sortBefore":
                properties.SortBefore = ReadList(value).ToArray();
                break;

            case "sortAfter":
                properties.SortAfter = ReadList(value).ToArray();
                break;

            case "author":
                properties.Author = value;
                break;

            case "version":
                try
                {
                    properties.Version = new Version(value);
                }
                catch (Exception e)
                {
                    diagnostics.AddError(
                        origin: path,
                        location: DiagnosticLocation.FromLine(line).WithZeroIndexedLines(),
                        code: "BUILDTXT",
                        message: "Failed to parse version: " + e.Message
                    );
                }

                break;

            case "displayName":
                properties.DisplayName = value;
                break;

            case "homepage":
                properties.Homepage = value;
                break;

            case "playableOnPreview":
                EnsureBooleanValue("playableOnPreview", value);
                properties.PlayableOnPreview = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                break;

            case "translationMod":
                EnsureBooleanValue("translationMod", value);
                properties.TranslationMod = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                break;

            case "hideCode":
                EnsureBooleanValue("hideCode", value);
                properties.HideCode = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                break;

            case "hideResources":
                EnsureBooleanValue("hideResources", value);
                properties.HideResources = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                break;

            case "includeSource":
                EnsureBooleanValue("includeSource", value);
                properties.IncludeSource = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                break;

            case "buildIgnore":
                properties.BuildIgnores = value.Split(',')
                                               .Select(s => s.Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))
                                               .Where(s => s.Length > 0)
                                               .ToArray();
                break;

            case "side":
                if (!Enum.TryParse<ModSide>(value, true, out var side) || !Enum.IsDefined(typeof(ModSide), side))
                {
                    diagnostics.AddError(
                        origin: path,
                        location: DiagnosticLocation.FromLine(line).WithZeroIndexedLines(),
                        code: "BUILDTXT",
                        message: "Failed to parse mod side (must be one of Both, Client, Server, NoSync): " + value
                    );
                }

                properties.Side = side;
                break;
        }

        return;

        void EnsureBooleanValue(string propertyName, string valueToCheck)
        {
            if (valueToCheck.ToLowerInvariant() is "true" or "false")
            {
                return;
            }

            // Just a warning because the tML parser only checks if something is
            // equal to "true", treating all other values as false.
            diagnostics.AddWarning(
                origin: path,
                location: DiagnosticLocation.FromLine(line).WithZeroIndexedLines(),
                code: "BUILDTXT",
                message: $"Property \"{propertyName}\" expects boolean values \"true\" or \"false\", got: {valueToCheck}"
            );
        }

        static IEnumerable<string> ReadList(string value)
        {
            return value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0);
        }
    }

    public byte[] ToBytes(string buildVersion)
    {
        using var memoryStream = new MemoryStream();
        using var writer = new BinaryWriter(memoryStream);

        if (DllReferences.Count > 0)
        {
            writer.Write("dllReferences");
            WriteList(DllReferences, writer);
        }

        if (ModReferences.Count > 0)
        {
            writer.Write("modReferences");
            WriteList(ModReferences, writer);
        }

        if (WeakReferences.Count > 0)
        {
            writer.Write("weakReferences");
            WriteList(WeakReferences, writer);
        }

        if (SortAfter.Length > 0)
        {
            writer.Write("sortAfter");
            WriteList(SortAfter, writer);
        }

        if (SortBefore.Length > 0)
        {
            writer.Write("sortBefore");
            WriteList(SortBefore, writer);
        }

        if (Author.Length > 0)
        {
            writer.Write("author");
            writer.Write(Author);
        }

        writer.Write("version");
        writer.Write(Version.ToString());
        if (DisplayName.Length > 0)
        {
            writer.Write("displayName");
            writer.Write(DisplayName);
        }

        if (Homepage.Length > 0)
        {
            writer.Write("homepage");
            writer.Write(Homepage);
        }

        if (Description.Length > 0)
        {
            writer.Write("description");
            writer.Write(Description);
        }

        if (!PlayableOnPreview)
        {
            writer.Write("!playableOnPreview");
        }

        if (TranslationMod)
        {
            writer.Write("translationMod");
        }

        if (!HideCode)
        {
            writer.Write("!hideCode");
        }

        if (!HideResources)
        {
            writer.Write("!hideResources");
        }

        if (IncludeSource)
        {
            writer.Write("includeSource");
        }

        if (EacPath.Length > 0)
        {
            writer.Write("eacPath");
            writer.Write(EacPath);
        }

        if (Side != ModSide.Both)
        {
            writer.Write("side");
            writer.Write((byte)Side);
        }

        if (ModSource.Length > 0)
        {
            writer.Write("modSource");
            writer.Write(ModSource);
        }

        writer.Write("buildVersion");
        writer.Write(buildVersion);

        writer.Write("");

        return memoryStream.ToArray();

        static void WriteList<T>(IEnumerable<T> list, BinaryWriter writer)
        {
            foreach (var item in list)
            {
                writer.Write(item!.ToString()!);
            }

            writer.Write("");
        }
    }
}
