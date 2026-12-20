using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using FileDBInterface.DatabaseAccess;
using FileDBInterface.Model;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Microsoft.Extensions.Logging;

namespace FileDBInterface.FilesystemAccess;

public class FilesystemAccess : IFilesystemAccess
{
    private const int MaxDirectoryTraversalDepth = 256;

    public IFileSystem FileSystem { get; }
    public IReadOnlyList<string> LastSkippedPaths => skippedPaths;

    private readonly ILogger logger;
    private readonly string filesRootDirectory;
    private readonly List<string> skippedPaths = [];

    public FilesystemAccess(IFileSystem fileSystem, ILoggerFactory loggerFactory, string filesRootDirectory)
    {
        FileSystem = fileSystem;
        this.logger = loggerFactory.CreateLogger<FilesystemAccess>();
        this.filesRootDirectory = filesRootDirectory;

        if (fileSystem.Directory.Exists(filesRootDirectory))
        {
            logger.LogInformation($"Using files root directory: {filesRootDirectory}");
        }
        else
        {
            logger.LogWarning($"Files root directory does not exist: {filesRootDirectory}");
        }
    }

    public IEnumerable<string> ListNewFilesystemFiles(string path, IEnumerable<string> blacklistedFilePathPatterns, IEnumerable<string> whitelistedFilePathPatterns, bool includeHiddenDirectories, IFilesAccess filesDbAccess)
    {
        skippedPaths.Clear();

        if (!FilesystemPathUtils.IsSameOrDescendant(path, filesRootDirectory))
        {
            yield break;
        }

        foreach (var filename in EnumerateFiles(path))
        {
            var internalPath = ToInternalFilesPath(filename);
            if (internalPath is null)
            {
                AddSkippedPath(filename, null);
                continue;
            }

            if (PathIsApplicable(internalPath, blacklistedFilePathPatterns, whitelistedFilePathPatterns, includeHiddenDirectories) &&
                // TODO: optimize by adding check if path exists
                filesDbAccess.GetFileByPath(internalPath) is null)
            {
                yield return internalPath;
            }
        }
    }

    public bool PathIsApplicable(string internalPath, IEnumerable<string> blacklistedFilePathPatterns, IEnumerable<string> whitelistedFilePathPatterns, bool includeHiddenDirectories)
    {
        return !PathIsBlacklisted(internalPath, blacklistedFilePathPatterns) &&
                PathIsWhitelisted(internalPath, whitelistedFilePathPatterns) &&
                PathIsVisible(internalPath, includeHiddenDirectories);
    }

    private static bool PathIsBlacklisted(string internalPath, IEnumerable<string> blacklistedFilePathPatterns)
    {
        return blacklistedFilePathPatterns.FirstOrDefault(pattern =>
            internalPath.Contains(pattern, StringComparison.Ordinal)) is not null;
    }

    private static bool PathIsWhitelisted(string internalPath, IEnumerable<string> whitelistedFilePathPatterns)
    {
        if (!whitelistedFilePathPatterns.Any())
        {
            return true;
        }

        return whitelistedFilePathPatterns.FirstOrDefault(pattern =>
            internalPath.EndsWith(pattern, StringComparison.OrdinalIgnoreCase)) is not null;
    }

    private static bool PathIsVisible(string internalPath, bool includeHiddenDirectories)
    {
        return includeHiddenDirectories || !PathIsHidden(internalPath);
    }

    private static bool PathIsHidden(string internalPath)
    {
        return internalPath.StartsWith('.') || internalPath.Contains("/.", StringComparison.Ordinal);
    }

    public IEnumerable<string> ListAllFilesystemDirectories()
    {
        var dirs = FileSystem.Directory.GetDirectories(filesRootDirectory, "*", SearchOption.AllDirectories);
        return dirs.Select(ToInternalFilesPath).OfType<string>();
    }

    private IEnumerable<string> EnumerateFiles(string rootDirectory)
    {
        var pendingDirectories = new Stack<(string Path, int Depth)>();
        var visitedDirectories = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal);
        pendingDirectories.Push((rootDirectory, 0));

        while (pendingDirectories.Count > 0)
        {
            var (currentDirectory, depth) = pendingDirectories.Pop();
            if (depth > MaxDirectoryTraversalDepth)
            {
                AddSkippedPath(currentDirectory, null);
                continue;
            }

            if (!visitedDirectories.Add(NormalizeTraversalPath(currentDirectory)))
            {
                continue;
            }

            string[] files;
            try
            {
                files = FileSystem.Directory.GetFiles(currentDirectory);
            }
            catch (Exception e) when (IsFilesystemAccessException(e))
            {
                AddSkippedPath(currentDirectory, e);
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            string[] subDirectories;
            try
            {
                subDirectories = FileSystem.Directory.GetDirectories(currentDirectory);
            }
            catch (Exception e) when (IsFilesystemAccessException(e))
            {
                AddSkippedPath(currentDirectory, e);
                continue;
            }

            foreach (var subDirectory in subDirectories)
            {
                pendingDirectories.Push((subDirectory, depth + 1));
            }
        }
    }

    private string NormalizeTraversalPath(string path)
    {
        try
        {
            return Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            logger.LogWarning(e, "Unable to normalize directory path while scanning: {Path}", path);
            return path.Replace('\\', '/').TrimEnd('/');
        }
    }

    private void AddSkippedPath(string path, Exception? exception)
    {
        skippedPaths.Add(path);
        if (exception is null)
        {
            logger.LogWarning("Skipping path while scanning: {Path}", path);
        }
        else
        {
            logger.LogWarning(exception, "Skipping inaccessible path while scanning: {Path}", path);
        }
    }

    private static bool IsFilesystemAccessException(Exception e)
    {
        return e is IOException or UnauthorizedAccessException or DirectoryNotFoundException or PathTooLongException;
    }

    public IEnumerable<FileModel> GetFilesMissingInFilesystem(IEnumerable<FileModel> allFiles)
    {
        foreach (var file in allFiles)
        {
            if (!FileSystem.File.Exists(ToAbsolutePath(file.Path)))
            {
                yield return file;
            }
        }
    }

    public string ToAbsolutePath(string internalPath)
    {
        var rootDirectory = NormalizePath(filesRootDirectory).TrimEnd('/');
        var relativePath = NormalizePath(internalPath).TrimStart('/');

        return string.IsNullOrEmpty(relativePath)
            ? $"{rootDirectory}/"
            : $"{rootDirectory}/{relativePath}";
    }

    private static string NormalizePath(string path)
    {
        path = path.Replace('\\', '/');
        return path.Length > 1 && path[1] == ':' ? path[2..] : path;
    }

    private string? ToInternalFilesPath(string path)
    {
        var internalPath = FilesystemPathUtils.ToRelativeInternalPath(path, filesRootDirectory);
        return internalPath is null ? null : FixInternalPath(internalPath);
    }

    private static string FixInternalPath(string internalPath)
    {
        internalPath = internalPath.Replace('\\', '/');
        while (internalPath.StartsWith('/'))
        {
            internalPath = internalPath[1..];
        }
        return internalPath;
    }

    public FileMetadata ParseFileMetadata(string path)
    {
        string? datetime = null;
        string? position = null;
        int? orientation = null;

        if (FileTypeSupportsExif(path))
        {
            ParseFileExif(path, out var dateTaken, out var location, out orientation);

            if (dateTaken is not null)
            {
                datetime = DatabaseParsing.DateTakenToFilesDatetime(dateTaken.Value);
            }

            if (location is not null)
            {
                position = DatabaseParsing.ToFilesPosition(location.Value.Latitude, location.Value.Longitude);
            }
        }

        if (datetime is null)
        {
            datetime = DatabaseParsing.PathToFilesDatetime(path);
        }

        return new FileMetadata(datetime, position, orientation);
    }

    private static bool FileTypeSupportsExif(string path)
    {
        var fileExtension = Path.GetExtension(path);
        return fileExtension switch
        {
            ".jpg" or ".jpeg" or ".JPG" or ".JPEG" => true,
            _ => false,
        };
    }

    private void ParseFileExif(string path, out DateTime? dateTaken, out GeoLocation? location, out int? orientation)
    {
        dateTaken = null;
        location = null;
        orientation = null;

        try
        {
            using var fileStream = FileSystem.FileStream.New(path, FileMode.Open, FileAccess.Read);
            var directories = ImageMetadataReader.ReadMetadata(fileStream);

            var subIfdDirectory = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            dateTaken = subIfdDirectory?.GetDateTime(ExifDirectoryBase.TagDateTimeOriginal);

            var gpsDir = directories.OfType<GpsDirectory>().FirstOrDefault();

            if (gpsDir is not null && gpsDir.TryGetGeoLocation(out var geoLocation) && !geoLocation.IsZero)
            {
                location = geoLocation;
            }

            if (TryGetOrientationTag(directories, out var orientationTag) &&
                orientationTag >= 1 && orientationTag <= 8)
            {
                orientation = orientationTag;
            }
        }
        catch (IOException)
        {
        }
        catch (ImageProcessingException)
        {
        }
        catch (MetadataException)
        {
        }
    }

    private static bool TryGetOrientationTag(IEnumerable<MetadataExtractor.Directory> directories, out int? orientation)
    {
        orientation = null;
        var ifd0Directory = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
        if (ifd0Directory is not null)
        {
            orientation = ifd0Directory.TryGetInt32(ExifDirectoryBase.TagOrientation, out int value) ? value : null;
        }
        return orientation is not null;
    }
}
