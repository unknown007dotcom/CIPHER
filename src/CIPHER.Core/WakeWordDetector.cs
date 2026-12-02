using System.Text.RegularExpressions;

namespace CIPHER.Core;

/// <summary>Result of wake-phrase detection.</summary>
public readonly record struct WakeWordResult(
    bool Detected,
    string CommandText,
    string OriginalText);

/// <summary>
/// Lightweight text wake-phrase handling. Microphone wake-word detection belongs to the voice
/// module; this class only normalizes typed or transcribed text.
/// </summary>
public sealed class WakeWordDetector
{
    public WakeWordDetector(string phrase = "Hey CIPHER")
    {
        Phrase = string.IsNullOrWhiteSpace(phrase) ? "Hey CIPHER" : phrase.Trim();
    }

    public string Phrase { get; }

    public WakeWordResult Process(string? input)
    {
        var original = input?.Trim() ?? string.Empty;
        if (original.Length == 0)
        {
            return new WakeWordResult(false, string.Empty, original);
        }

        foreach (var candidate in GetCandidatePhrases())
        {
            var escapedPhrase = Regex.Escape(candidate);
            var match = Regex.Match(
                original,
                $"^\\s*{escapedPhrase}(?:\\s*[:,\\-]\\s*|\\s+|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            if (match.Success)
            {
                var command = original[match.Length..].Trim();
                return new WakeWordResult(true, command, original);
            }
        }

        return new WakeWordResult(false, original, original);
    }

    private IEnumerable<string> GetCandidatePhrases()
    {
        var parts = Phrase
            .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            yield return part;

            if (string.Equals(part, "Hey CIPHER", StringComparison.OrdinalIgnoreCase))
            {
                // Offline Vosk STT phonetic variants + natural Jarvis wake aliases.
                yield return "Hey Cypher";
                yield return "Hey Safer";
                yield return "Hey Sifer";
                yield return "OK CIPHER";
                yield return "Okay CIPHER";
                yield return "Hey Jarvis";
                yield return "Jarvis";
            }
            else if (string.Equals(part, "Hey Jarvis", StringComparison.OrdinalIgnoreCase))
            {
                yield return "Jarvis";
                yield return "OK Jarvis";
            }
        }
    }

    public static string NormalizeWhitespace(string? value)
    {
        return Regex.Replace(value?.Trim() ?? string.Empty, "\\s+", " ");
    }
}
