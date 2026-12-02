namespace CIPHER.Core;

/// <summary>Lexical protection and canonical resolution for file-system operations.</summary>
public static class PathSafety
{
    public static string NormalizePath(string path, string? workingDirectory = null)
    {
        var expanded = Environment.ExpandEnvironmentVariables(Unquote(path.Trim()));
        return Path.GetFullPath(expanded, workingDirectory ?? Environment.CurrentDirectory);
    }

    public static string Unquote(string value)
    {
        var result = value.Trim();
        return result.Length >= 2 &&
               ((result[0] == '"' && result[^1] == '"') ||
                (result[0] == '\'' && result[^1] == '\''))
            ? result[1..^1].Trim()
            : result;
    }

    /// <summary>
    /// Resolves the effective target path for <see cref="IntentKind.CreateFolder"/> and
    /// <see cref="IntentKind.CreateFile"/>, combining an optional child name argument so
    /// policy and execution always inspect the identical resolved path.
    /// </summary>
    public static string? ResolveCreateTargetPath(string? target, string? argument, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return target;
        }

        try
        {
            var basePath = NormalizePath(target, workingDirectory);
            if (string.IsNullOrWhiteSpace(argument))
            {
                return basePath;
            }

            return Path.GetFullPath(Path.Combine(basePath, Environment.ExpandEnvironmentVariables(Unquote(argument))));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return target;
        }
    }

    /// <summary>
    /// Resolves the effective destination path for copy, move, and rename commands. Bare
    /// filenames resolve inside the source's parent directory (matching rename/copy UX),
    /// which policy must evaluate so copying from a protected directory to a bare filename
    /// cannot target that protected directory.
    /// </summary>
    public static string? ResolveDestinationPath(string? sourceText, string? destinationText, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(destinationText))
        {
            return destinationText;
        }

        try
        {
            var effectiveWorkingDirectory = workingDirectory ?? Environment.CurrentDirectory;
            var unquotedDestination = Environment.ExpandEnvironmentVariables(Unquote(destinationText));
            string destination;

            if (!string.IsNullOrWhiteSpace(sourceText) &&
                !Path.IsPathFullyQualified(unquotedDestination) &&
                string.IsNullOrEmpty(Path.GetDirectoryName(unquotedDestination)))
            {
                var normalizedSource = NormalizePath(sourceText, effectiveWorkingDirectory);
                var sourceDirectory = Path.GetDirectoryName(normalizedSource) ?? effectiveWorkingDirectory;
                destination = Path.GetFullPath(Path.Combine(sourceDirectory, unquotedDestination));
            }
            else
            {
                destination = NormalizePath(unquotedDestination, effectiveWorkingDirectory);
            }

            if (!string.IsNullOrWhiteSpace(sourceText) && Directory.Exists(destination))
            {
                var normalizedSource = NormalizePath(sourceText, effectiveWorkingDirectory);
                var sourceName = Path.GetFileName(normalizedSource.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(sourceName))
                {
                    destination = Path.Combine(destination, sourceName);
                }
            }

            return destination;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return destinationText;
        }
    }

    /// <summary>
    /// Returns true for operating-system and CIPHER security-critical locations that CIPHER
    /// must never delete, overwrite, or use as a mutating file-operation destination.
    /// </summary>
    public static bool IsProtectedPath(string? path, out string reason, string? workingDirectory = null)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "No path was supplied.";
            return true;
        }

        string fullPath;
        try
        {
            fullPath = NormalizePath(path, workingDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = $"The path is invalid: {ex.Message}";
            return true;
        }

        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(TrimSeparator(fullPath), TrimSeparator(root), StringComparison.OrdinalIgnoreCase))
        {
            reason = "A drive root cannot be used for this operation.";
            return true;
        }

        var protectedDirectories = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };

        foreach (var directory in protectedDirectories.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            if (IsSameOrDescendant(fullPath, directory))
            {
                reason = $"'{fullPath}' is inside a protected Windows directory.";
                return true;
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile) &&
            string.Equals(TrimSeparator(fullPath), TrimSeparator(userProfile), StringComparison.OrdinalIgnoreCase))
        {
            reason = "The user profile root cannot be deleted or overwritten.";
            return true;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var installRoot = Path.Combine(localAppData, "CIPHERProgram");
            if (IsSameOrDescendant(fullPath, installRoot))
            {
                reason = $"'{fullPath}' is inside CIPHER's installed program directory.";
                return true;
            }

            var cipherDataRoot = Path.Combine(localAppData, "CIPHER");
            if (string.Equals(TrimSeparator(fullPath), TrimSeparator(cipherDataRoot), StringComparison.OrdinalIgnoreCase))
            {
                reason = "CIPHER's profile root directory cannot be deleted or overwritten.";
                return true;
            }

            var protectedCipherDirectories = new[]
            {
                Path.Combine(cipherDataRoot, "logs"),
                Path.Combine(cipherDataRoot, "secrets"),
                Path.Combine(cipherDataRoot, "Quarantine")
            };

            foreach (var cipherDir in protectedCipherDirectories)
            {
                if (IsSameOrDescendant(fullPath, cipherDir))
                {
                    reason = $"'{fullPath}' is inside a protected CIPHER internal directory.";
                    return true;
                }
            }

            var protectedCipherFiles = new[]
            {
                Path.Combine(cipherDataRoot, "settings.json"),
                Path.Combine(cipherDataRoot, "settings.json.tmp"),
                Path.Combine(cipherDataRoot, "cipher-memory.db"),
                Path.Combine(cipherDataRoot, "cipher-memory.db-wal"),
                Path.Combine(cipherDataRoot, "cipher-memory.db-shm")
            };

            var trimmedFullPath = TrimSeparator(fullPath);
            if (protectedCipherFiles.Any(file => string.Equals(trimmedFullPath, file, StringComparison.OrdinalIgnoreCase)))
            {
                reason = $"'{fullPath}' is an internal CIPHER state file and cannot be modified through file commands.";
                return true;
            }
        }

        return false;
    }

    public static bool IsSameOrDescendant(string candidate, string directory)
    {
        var normalizedCandidate = TrimSeparator(Path.GetFullPath(candidate));
        var normalizedDirectory = TrimSeparator(Path.GetFullPath(directory));

        return string.Equals(normalizedCandidate, normalizedDirectory, StringComparison.OrdinalIgnoreCase) ||
               normalizedCandidate.StartsWith(
                   normalizedDirectory + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase) ||
               normalizedCandidate.StartsWith(
                   normalizedDirectory + Path.AltDirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsStrictDescendant(string candidate, string directory)
    {
        var normalizedCandidate = TrimSeparator(Path.GetFullPath(candidate));
        var normalizedDirectory = TrimSeparator(Path.GetFullPath(directory));

        return !string.Equals(normalizedCandidate, normalizedDirectory, StringComparison.OrdinalIgnoreCase) &&
               (normalizedCandidate.StartsWith(
                    normalizedDirectory + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase) ||
                normalizedCandidate.StartsWith(
                    normalizedDirectory + Path.AltDirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsCipherSecretOrAuditFile(string? path, out string reason, string? workingDirectory = null)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return false;
        }

        try
        {
            var fullPath = NormalizePath(path, workingDirectory);
            var cipherRoot = Path.Combine(localAppData, "CIPHER");
            if (!IsSameOrDescendant(fullPath, cipherRoot))
            {
                return false;
            }

            var resultsDir = Path.Combine(cipherRoot, "Results");
            var downloadsDir = Path.Combine(cipherRoot, "Downloads");
            if (IsStrictDescendant(fullPath, resultsDir) || IsStrictDescendant(fullPath, downloadsDir))
            {
                return false;
            }

            reason = $"'{fullPath}' is inside CIPHER's internal secret/audit storage and cannot be accessed through file commands.";
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = $"The path is invalid: {ex.Message}";
            return true;
        }
    }

    private static string TrimSeparator(string path)
    {
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
