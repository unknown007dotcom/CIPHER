using System.Globalization;
using System.Text.RegularExpressions;

namespace CIPHER.Core;

/// <summary>
/// Converts spoken English number words (0–100, e.g. "thirty five", "one hundred", "two")
/// emitted by offline Vosk speech recognition into integer values for volume and tab commands.
/// </summary>
public static class SpokenNumberNormalizer
{
    private static readonly Dictionary<string, int> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0,
        ["one"] = 1,
        ["first"] = 1,
        ["two"] = 2,
        ["second"] = 2,
        ["three"] = 3,
        ["third"] = 3,
        ["four"] = 4,
        ["fourth"] = 4,
        ["five"] = 5,
        ["fifth"] = 5,
        ["six"] = 6,
        ["sixth"] = 6,
        ["seven"] = 7,
        ["eighth"] = 8,
        ["eight"] = 8,
        ["nine"] = 9,
        ["ten"] = 10,
        ["eleven"] = 11,
        ["twelve"] = 12,
        ["thirteen"] = 13,
        ["fourteen"] = 14,
        ["fifteen"] = 15,
        ["sixteen"] = 16,
        ["seventeen"] = 17,
        ["eighteen"] = 18,
        ["nineteen"] = 19
    };

    private static readonly Dictionary<string, int> Tens = new(StringComparer.OrdinalIgnoreCase)
    {
        ["twenty"] = 20,
        ["thirty"] = 30,
        ["forty"] = 40,
        ["fifty"] = 50,
        ["sixty"] = 60,
        ["seventy"] = 70,
        ["eighty"] = 80,
        ["ninety"] = 90
    };

    public static bool TryParseZeroToHundred(string? raw, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = Regex.Replace(raw.Trim(), "(?:\\s*%|\\s+percent)$", string.Empty, RegexOptions.IgnoreCase).Trim();
        if (int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) &&
            numeric is >= 0 and <= 100)
        {
            value = numeric;
            return true;
        }

        var tokens = cleaned
            .Replace('-', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        if (tokens.Length == 1)
        {
            if (string.Equals(tokens[0], "hundred", StringComparison.OrdinalIgnoreCase))
            {
                value = 100;
                return true;
            }

            if (Units.TryGetValue(tokens[0], out value) || Tens.TryGetValue(tokens[0], out value))
            {
                return true;
            }

            return false;
        }

        if (tokens.Length == 2)
        {
            if ((string.Equals(tokens[0], "one", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(tokens[0], "a", StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(tokens[1], "hundred", StringComparison.OrdinalIgnoreCase))
            {
                value = 100;
                return true;
            }

            if (Tens.TryGetValue(tokens[0], out var tensVal) &&
                Units.TryGetValue(tokens[1], out var unitVal) &&
                unitVal is >= 1 and <= 9)
            {
                value = tensVal + unitVal;
                return true;
            }
        }

        return false;
    }
}
