using FileDBInterface.FilesystemAccess;
using Xunit;

namespace FileDBInterface.Tests.FilesystemAccess;

public class FilesystemPathUtilsTests
{
    [Fact]
    public void IsSameOrDescendant_WithSameDirectory_ReturnsTrue()
    {
        Assert.True(FilesystemPathUtils.IsSameOrDescendant(@"C:\collection", @"C:\collection"));
    }

    [Fact]
    public void IsSameOrDescendant_WithSubdirectory_ReturnsTrue()
    {
        Assert.True(FilesystemPathUtils.IsSameOrDescendant(@"C:\collection\photos", @"C:\collection"));
    }

    [Fact]
    public void IsSameOrDescendant_WithTraversalOutsideRoot_ReturnsFalse()
    {
        Assert.False(FilesystemPathUtils.IsSameOrDescendant(
            @"C:\collection\..\outside",
            @"C:\collection"));
    }

    [Fact]
    public void IsSameOrDescendant_WithTraversalWithinRoot_ReturnsTrue()
    {
        Assert.True(FilesystemPathUtils.IsSameOrDescendant(
            @"C:\collection\photos\..\videos",
            @"C:\collection"));
    }

    [Fact]
    public void IsSameOrDescendant_WithSiblingPrefix_ReturnsFalse()
    {
        Assert.False(FilesystemPathUtils.IsSameOrDescendant(@"C:\collection-other\photos", @"C:\collection"));
    }

    [Fact]
    public void IsSameOrDescendant_WithUncSubdirectory_ReturnsTrue()
    {
        Assert.True(FilesystemPathUtils.IsSameOrDescendant(@"\\server\share\photos", @"\\server\share"));
    }

    [Fact]
    public void ToRelativeInternalPath_WithSameDirectory_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, FilesystemPathUtils.ToRelativeInternalPath(@"C:\collection", @"C:\collection"));
    }

    [Fact]
    public void ToRelativeInternalPath_WithSubdirectory_ReturnsForwardSlashPath()
    {
        Assert.Equal("photos/2026", FilesystemPathUtils.ToRelativeInternalPath(@"C:\collection\photos\2026", @"C:\collection"));
    }

    [Fact]
    public void ToRelativeInternalPath_WithSiblingPrefix_ReturnsNull()
    {
        Assert.Null(FilesystemPathUtils.ToRelativeInternalPath(@"C:\collection-other\photos", @"C:\collection"));
    }

    [Fact]
    public void ToRelativeInternalPath_WithUncSubdirectory_ReturnsForwardSlashPath()
    {
        Assert.Equal("photos", FilesystemPathUtils.ToRelativeInternalPath(@"\\server\share\photos", @"\\server\share"));
    }

    [Fact]
    public void IsSameOrDescendant_WithPosixSubdirectory_ReturnsTrue()
    {
        Assert.True(FilesystemPathUtils.IsSameOrDescendant(
            "/home/user/collection/photos",
            "/home/user/collection"));
    }

    [Fact]
    public void IsSameOrDescendant_WithPosixFilesystemRoot_ReturnsTrue()
    {
        Assert.True(FilesystemPathUtils.IsSameOrDescendant(
            "/home/user/collection",
            "/"));
    }

    [Fact]
    public void IsSameOrDescendant_WithWindowsFilesystemRoot_ReturnsTrue()
    {
        Assert.True(FilesystemPathUtils.IsSameOrDescendant(
            @"C:\collection",
            @"C:\"));
    }

    [Fact]
    public void IsSameOrDescendant_WithPosixPathDifferentCase_ReturnsFalse()
    {
        Assert.False(FilesystemPathUtils.IsSameOrDescendant(
            "/home/User/collection/photos",
            "/home/user/collection"));
    }

    [Fact]
    public void ToRelativeInternalPath_WithPosixSubdirectory_ReturnsForwardSlashPath()
    {
        Assert.Equal(
            "photos/2026/image.jpg",
            FilesystemPathUtils.ToRelativeInternalPath(
                "/home/user/collection/photos/2026/image.jpg",
                "/home/user/collection"));
    }

    [Fact]
    public void ToRelativeInternalPath_WithFilesystemRoot_ReturnsPathWithoutLeadingSlash()
    {
        Assert.Equal(
            "home/user/collection",
            FilesystemPathUtils.ToRelativeInternalPath(
                "/home/user/collection",
                "/"));
    }
}
