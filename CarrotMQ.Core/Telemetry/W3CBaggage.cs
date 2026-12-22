using System;
using System.Collections.Generic;
using System.Text;

namespace CarrotMQ.Core.Telemetry;

/// <summary>
/// Encodes and decodes the W3C <c>baggage</c> header value (https://www.w3.org/TR/baggage/).
/// </summary>
internal static class W3CBaggage
{
    /// <summary>Maximum length of a header value, in characters.</summary>
    internal const int MaxLength = 8192;

    /// <summary>Maximum number of entries in a header value.</summary>
    internal const int MaxEntries = 180;

    /// <summary>
    /// Serializes <paramref name="entries" /> into a <c>baggage</c> header value with percent-encoded values.
    /// Entries with an invalid key, a <c>null</c> value or a value that is not valid UTF-16 (an unpaired surrogate),
    /// and entries beyond the size limits, are skipped.
    /// </summary>
    /// <returns>The header value, or <c>null</c> when no entry was written.</returns>
    public static string? Serialize(IEnumerable<KeyValuePair<string, string?>> entries)
    {
        var builder = new StringBuilder();
        var count = 0;

        foreach (var entry in entries)
        {
            if (count == MaxEntries) break;
            if (entry.Value is null || entry.Value.Length > MaxLength || !IsToken(entry.Key)) continue;
            if (HasUnpairedSurrogate(entry.Value)) continue;

            var member = entry.Key + "=" + Uri.EscapeDataString(entry.Value);
            var separatorLength = builder.Length > 0 ? 1 : 0;
            if (builder.Length + separatorLength + member.Length > MaxLength) continue;

            if (separatorLength > 0) builder.Append(',');
            builder.Append(member);
            count++;
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>
    /// Parses a <c>baggage</c> header value. Members with an invalid key or without <c>=</c> are skipped, member
    /// properties are dropped, and a value longer than <see cref="MaxLength" /> yields no entries.
    /// </summary>
    /// <returns>The entries in header order, values percent-decoded; never throws.</returns>
    public static IReadOnlyList<KeyValuePair<string, string>> Parse(string? header)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (header is null || header.Length > MaxLength || string.IsNullOrWhiteSpace(header)) return result;

        foreach (var member in header.Split(','))
        {
            if (result.Count == MaxEntries) break;

            var propertiesStart = member.IndexOf(';');
            var pair = propertiesStart < 0 ? member : member.Substring(0, propertiesStart);
            var separator = pair.IndexOf('=');
            if (separator <= 0) continue;

            var key = pair.Substring(0, separator).Trim(' ', '\t');
            if (!IsToken(key)) continue;

            var value = pair.Substring(separator + 1).Trim(' ', '\t');
            result.Add(new KeyValuePair<string, string>(key, Uri.UnescapeDataString(value)));
        }

        return result;
    }

    // .NET Framework's Uri.EscapeDataString throws on these; .NET replaces them with U+FFFD.
    private static bool HasUnpairedSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(value[i])) return true;
        }

        return false;
    }

    private static bool IsToken(string? key)
    {
        if (key is null || key.Length == 0) return false;

        foreach (var c in key)
        {
            var valid = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
                || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
            if (!valid) return false;
        }

        return true;
    }
}
