using System.IO.Enumeration;

namespace DbDiagnostics.Core.Logs;

/// <summary>
/// The set of log files exposed to clients. Every path coming from a client is resolved here and
/// must stay inside the configured root: absolute paths, ".." traversal and symbolic links are refused.
/// </summary>
public sealed class LogFileCatalog
{
    private readonly LogOptions _options;
    private readonly string? _root;

    public LogFileCatalog(LogOptions options)
    {
        _options = options;
        _root = string.IsNullOrWhiteSpace(options.Directory)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Directory)) + Path.DirectorySeparatorChar;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public bool IsConfigured => _root is not null;

    public IReadOnlyList<LogFileInfo> ListFiles()
    {
        var root = RequireRoot();
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
        };

        return Directory.EnumerateFiles(root, "*", enumeration)
            .Where(path => MatchesPatterns(Path.GetFileName(path)))
            .Select(path => Describe(root, path))
            .OfType<LogFileInfo>()
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // A file rotated away between enumeration and inspection is simply not listed.
    private static LogFileInfo? Describe(string root, string path)
    {
        try
        {
            var info = new FileInfo(path);
            return new LogFileInfo(ToRelative(root, info.FullName), info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Maps a client supplied relative name to a full path inside the root.</summary>
    public string Resolve(string name) => Resolve(name, ListFiles());

    /// <summary>As <see cref="Resolve(string)"/>, against a listing the caller already has.</summary>
    public string Resolve(string name, IReadOnlyList<LogFileInfo> listed)
    {
        var root = RequireRoot();
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name))
        {
            throw new DiagnosticsException("Log file names must be relative to the log directory.");
        }

        var fullPath = Path.GetFullPath(Path.Combine(root, name));
        if (!fullPath.StartsWith(root, PathComparison))
        {
            throw new DiagnosticsException("The log file must be inside the log directory.");
        }

        var info = new FileInfo(fullPath);
        if (!info.Exists || !MatchesPatterns(info.Name))
        {
            throw new DiagnosticsException($"Log file '{name}' was not found. Use list_log_files to see the available files.");
        }

        if (HasLinkBelowRoot(root, info))
        {
            throw new DiagnosticsException("Symbolic links are not followed.");
        }

        // The name must be one that list_log_files shows: this rules out aliases the file system would
        // also accept, such as Windows 8.3 short names or alternate data streams ("app.txt:x.log").
        var relative = ToRelative(root, info.FullName);
        if (!listed.Any(f => string.Equals(f.Name, relative, PathComparison)))
        {
            throw new DiagnosticsException($"Log file '{name}' was not found. Use list_log_files to see the available files.");
        }

        return info.FullName;
    }

    // The file and every directory between it and the root must be real entries: a linked
    // directory ("logs/link -> /etc") would otherwise lead outside the root.
    private static bool HasLinkBelowRoot(string root, FileInfo file)
    {
        if (file.LinkTarget is not null)
        {
            return true;
        }

        for (var directory = file.Directory; directory is not null; directory = directory.Parent)
        {
            var path = Path.TrimEndingDirectorySeparator(directory.FullName) + Path.DirectorySeparatorChar;
            if (path.Length <= root.Length)
            {
                return false;
            }

            if (directory.LinkTarget is not null)
            {
                return true;
            }
        }

        return false;
    }

    public string ToRelativeName(string fullPath) => ToRelative(RequireRoot(), fullPath);

    private string RequireRoot() =>
        _root ?? throw new DiagnosticsException("No log directory is configured (set Logs:Directory).");

    private bool MatchesPatterns(string fileName) =>
        _options.FilePatterns.Any(p => FileSystemName.MatchesSimpleExpression(p, fileName, ignoreCase: true));

    private static string ToRelative(string root, string fullPath) =>
        Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
}
