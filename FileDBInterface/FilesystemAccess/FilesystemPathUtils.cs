using System;
using System.Collections.Generic;
using System.IO;

namespace FileDBInterface.FilesystemAccess;

public static class FilesystemPathUtils
{
    public static bool IsSameOrDescendant(string path, string rootDirectory)
    {
        var normalizedPath = NormalizeForComparison(path);
        var normalizedRoot = NormalizeForComparison(rootDirectory);

        if (normalizedPath.Length == 0 || normalizedRoot.Length == 0)
        {
            return false;
        }

        var comparison = UsesCaseInsensitiveComparison(normalizedPath, normalizedRoot)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var descendantPrefix = normalizedRoot.EndsWith('/')
            ? normalizedRoot
            : $"{normalizedRoot}/";

        return normalizedPath.Equals(normalizedRoot, comparison) ||
            normalizedPath.StartsWith(descendantPrefix, comparison);
    }

    public static string? ToRelativeInternalPath(string path, string rootDirectory)
    {
        var normalizedPath = NormalizeForComparison(path);
        var normalizedRoot = NormalizeForComparison(rootDirectory);

        if (normalizedPath.Length == 0 ||
            normalizedRoot.Length == 0 ||
            !IsSameOrDescendant(normalizedPath, normalizedRoot))
        {
            return null;
        }

        if (normalizedPath.Length == normalizedRoot.Length)
        {
            return string.Empty;
        }

        var relativePathStart = normalizedRoot.EndsWith('/')
            ? normalizedRoot.Length
            : normalizedRoot.Length + 1;
        return normalizedPath[relativePathStart..];
    }

    private static string NormalizeForComparison(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var normalized = path.Replace('\\', '/');
        if (!PathIsRooted(normalized))
        {
            normalized = Path.GetFullPath(normalized).Replace('\\', '/');
        }

        string root;
        string remaining;
        if (IsWindowsDrivePath(normalized))
        {
            root = normalized[..3];
            remaining = normalized[3..];
        }
        else if (normalized.StartsWith("//", StringComparison.Ordinal))
        {
            var segments = normalized[2..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2)
            {
                root = $"//{segments[0]}/{segments[1]}";
                remaining = string.Join("/", segments, 2, segments.Length - 2);
            }
            else
            {
                root = $"//{string.Join("/", segments)}";
                remaining = string.Empty;
            }
        }
        else
        {
            root = "/";
            remaining = normalized.TrimStart('/');
        }

        List<string> normalizedSegments = [];
        foreach (var segment in remaining.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (normalizedSegments.Count > 0)
                {
                    normalizedSegments.RemoveAt(normalizedSegments.Count - 1);
                }

                continue;
            }

            normalizedSegments.Add(segment);
        }

        if (normalizedSegments.Count == 0)
        {
            return root;
        }

        return root.EndsWith('/')
            ? root + string.Join("/", normalizedSegments)
            : $"{root}/{string.Join("/", normalizedSegments)}";
    }

    private static bool PathIsRooted(string path)
    {
        return path.StartsWith('/') || IsWindowsDrivePath(path);
    }

    private static bool UsesCaseInsensitiveComparison(string path, string rootDirectory)
    {
        return IsWindowsDrivePath(path) ||
            IsWindowsDrivePath(rootDirectory) ||
            path.StartsWith("//") ||
            rootDirectory.StartsWith("//");
    }

    private static bool IsWindowsDrivePath(string path)
    {
        return path.Length >= 3 &&
            char.IsLetter(path[0]) &&
            path[1] == ':' &&
            path[2] == '/';
    }

}
