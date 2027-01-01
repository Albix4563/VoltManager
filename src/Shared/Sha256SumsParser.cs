using System;
using System.Collections.Generic;
using System.Linq;

namespace VoltManager.Updates;

internal static class Sha256SumsParser
{
    private const int HashLength = 64;
    private const int MinimumSeparatorLength = 2;

    /// <exception cref="FormatException">The document is empty, malformed or lists a file twice.</exception>
    internal static IReadOnlyDictionary<string, string> Parse(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string rawLine in (content ?? string.Empty).Split('\r', '\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            if (line.Length <= HashLength + MinimumSeparatorLength)
                throw new FormatException("Malformed SHA256SUMS line.");

            string hash = line.Substring(0, HashLength);
            if (!hash.All(IsHex))
                throw new FormatException("Malformed SHA256SUMS hash.");

            string remainder = line.Substring(HashLength);
            string fileName = remainder.TrimStart();
            if (remainder.Length - fileName.Length < MinimumSeparatorLength)
                throw new FormatException("Malformed SHA256SUMS separator.");
            if (result.ContainsKey(fileName))
                throw new FormatException("Duplicate SHA256SUMS file name.");

            result.Add(fileName, hash.ToLowerInvariant());
        }

        if (result.Count == 0)
            throw new FormatException("Empty SHA256SUMS file.");
        return result;
    }

    private static bool IsHex(char c)
        => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
}
