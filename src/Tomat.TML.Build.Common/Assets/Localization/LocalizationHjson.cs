using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Hjson;

namespace Tomat.TML.Build.Common.Assets.Localization;

internal sealed record LocalizationError(
    string Message,
    int Line = 0,
    int Column = 0
);

internal static class LocalizationHjson
{
    private sealed class KeyReader : IJsonReader
    {
        private readonly Stack<(string Name, HashSet<string>? Keys)> parents = new();
        private HashSet<string>? keys;

        public LocalizationError? Error { get; private set; }

        public void Key(string key)
        {
            keys ??= new HashSet<string>(StringComparer.Ordinal);
            if (!keys.Add(key) && Error is null)
            {
                var path = string.Join(".", parents.Reverse().Select(parent => parent.Name).Append(key));
                {
                    Error = new LocalizationError($"Duplicate localization key '{path}'.");
                }
            }

            parents.Push((key, keys));
            keys = null;
        }

        public void Index(int index)
        {
            parents.Push((index.ToString(), keys));
            keys = null;
        }

        public void Value(JsonValue value)
        {
            keys = parents.Pop().Keys;
        }
    }

    private static readonly Regex error_location = new(@" At line (\d+), column (\d+)", RegexOptions.Compiled);

    public static JsonObject? Parse(string text, out LocalizationError? error)
    {
        try
        {
            using var reader = new StringReader(text);
            var keys = new KeyReader();
            if (HjsonValue.Load(reader, keys) is not JsonObject root)
            {
                error = new LocalizationError("Expected a localization object at the root of the HJSON file.", 1, 1);
                return null;
            }

            error = keys.Error;
            return error is null ? root : null;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            var match = error_location.Match(e.Message);
            error = match.Success && int.TryParse(match.Groups[1].Value, out var line) && int.TryParse(match.Groups[2].Value, out var column)
                ? new LocalizationError(e.Message[..match.Index], line, column)
                : new LocalizationError(e.Message);
            return null;
        }
    }
}
