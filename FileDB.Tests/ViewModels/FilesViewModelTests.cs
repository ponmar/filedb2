using FakeItEasy;
using FileDB.Dialogs;
using FileDB.Model;
using FileDB.ViewModels;
using FileDBInterface.DatabaseAccess;
using FileDBInterface.Exceptions;
using FileDBInterface.FilesystemAccess;
using FileDB.Services;
using FileDB.Lang;
using System.IO.Abstractions;
using FileDB.Infrastructure;
using Xunit;

namespace FileDB.Tests.ViewModels;

public class FilesViewModelTests
{
    private readonly IConfigProvider configProvider = A.Fake<IConfigProvider>();
    private readonly IDatabaseAccessProvider dbAccessProvider = A.Fake<IDatabaseAccessProvider>();
    private readonly IDatabaseAccess dbAccess = A.Fake<IDatabaseAccess>();
    private readonly IFilesystemAccessProvider filesystemAccessProvider = A.Fake<IFilesystemAccessProvider>();
    private readonly IFilesystemAccess filesystemAccess = A.Fake<IFilesystemAccess>();
    private readonly IDialogs dialogs = A.Fake<IDialogs>();
    private readonly IFileSystem fileSystem = A.Fake<IFileSystem>();
    private readonly ICriteriaViewModel criteriaViewModel = A.Fake<ICriteriaViewModel>();

    public FilesViewModelTests()
    {
        A.CallTo(() => dbAccessProvider.DbAccess).Returns(dbAccess);
        A.CallTo(() => filesystemAccessProvider.FilesystemAccess).Returns(filesystemAccess);
        A.CallTo(() => filesystemAccess.FileSystem).Returns(fileSystem);
        A.CallTo(() => configProvider.FilePaths).Returns(new ApplicationFilePaths("/files", "/config.json", "/db.db"));
        A.CallTo(() => configProvider.Config).Returns(new ConfigBuilder().Build());
    }

    [Fact]
    public void Constructor_UsesConfiguredRootDirectory()
    {
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());

        Assert.Equal("/files", viewModel.SubdirToScan);
        Assert.True(viewModel.FindFileMetadata);
        Assert.False(viewModel.CanImportNewFiles);
    }

    [Fact]
    public void CanImportNewFiles_TracksSelectionAndReadonlyState()
    {
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());
        viewModel.NewFiles.Add(new NewFile("a.jpg", "2025-01-01"));

        Assert.False(viewModel.CanImportNewFiles);

        viewModel.SelectedFiles.Add(viewModel.NewFiles[0]);

        Assert.True(viewModel.CanImportNewFiles);

        viewModel.ReadOnly = true;

        Assert.False(viewModel.CanImportNewFiles);
    }

    [Fact]
    public void CanImportNewFiles_WithMissingDatabase_ReturnsFalse()
    {
        A.CallTo(() => dbAccessProvider.DbAccess).Returns(new NoDatabaseAccess());
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());
        viewModel.SelectedFiles.Add(new NewFile("a.jpg", "2025-01-01"));

        Assert.False(viewModel.CanImportNewFiles);
    }

    [Fact]
    public void CanImportNewFiles_RefreshesWhenDatabaseBecomesAvailable()
    {
        var databaseAvailable = false;
        A.CallTo(() => dbAccessProvider.DbAccess)
            .ReturnsLazily(() => databaseAvailable ? dbAccess : new NoDatabaseAccess());
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());
        viewModel.SelectedFiles.Add(new NewFile("a.jpg", "2025-01-01"));

        Assert.False(viewModel.CanImportNewFiles);

        databaseAvailable = true;
        Messenger.Send<ConfigUpdated>();

        Assert.True(viewModel.CanImportNewFiles);
    }

    [Fact]
    public void SelectAllAndSelectNoneCommands_MoveFilesBetweenCollections()
    {
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());
        viewModel.NewFiles.Add(new NewFile("a.jpg", "2025-01-01"));
        viewModel.NewFiles.Add(new NewFile("b.jpg", "2025-01-02"));

        viewModel.SelectAllCommand.Execute(null);

        Assert.Equal(2, viewModel.SelectedFiles.Count);

        viewModel.SelectNoneCommand.Execute(null);

        Assert.Empty(viewModel.SelectedFiles);
    }

    [Fact]
    public async Task BrowseSubDirectoryAsync_SelectedDirectory_AppendsToRoot()
    {
        A.CallTo(() => dialogs.ShowBrowseExistingSubDirectoryDialogAsync(A<string>._, A<string>._)).Returns("subdir");

        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());

        await viewModel.BrowseSubDirectoryCommand.ExecuteAsync(null);

        Assert.Equal(Path.Combine("/files", "subdir"), viewModel.SubdirToScan);
    }

    [Fact]
    public async Task BrowseSubDirectoryAsync_Cancelled_KeepsRoot()
    {
        A.CallTo(() => dialogs.ShowBrowseExistingSubDirectoryDialogAsync(A<string>._, A<string>._)).Returns((string?)null);

        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());

        await viewModel.BrowseSubDirectoryCommand.ExecuteAsync(null);

        Assert.Equal("/files", viewModel.SubdirToScan);
    }

    [Fact]
    public async Task ScanNewFilesInDirectoryAsync_EmptyDirectory_ShowsError()
    {
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>())
        {
            SubdirToScan = string.Empty,
        };

        await viewModel.ScanNewFilesInDirectoryCommand.ExecuteAsync(null);

        A.CallTo(() => dialogs.ShowErrorDialogAsync(A<string>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ScanNewFilesInDirectoryAsync_DirectoryDoesNotExist_ShowsError()
    {
        A.CallTo(() => fileSystem.Directory.Exists(A<string>._)).Returns(false);
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>())
        {
            SubdirToScan = "/files/subdir",
        };

        await viewModel.ScanNewFilesInDirectoryCommand.ExecuteAsync(null);

        A.CallTo(() => dialogs.ShowErrorDialogAsync(A<string>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ScanNewFilesInDirectoryAsync_DirectoryOutsideRoot_ShowsError()
    {
        A.CallTo(() => fileSystem.Directory.Exists(A<string>._)).Returns(true);
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>())
        {
            SubdirToScan = @"C:\other",
        };

        await viewModel.ScanNewFilesInDirectoryCommand.ExecuteAsync(null);

        A.CallTo(() => dialogs.ShowErrorDialogAsync(A<string>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ScanNewFilesAsync_UserDeclines_DoesNothing()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(false);
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());

        await viewModel.ScanNewFilesCommand.ExecuteAsync(null);

        A.CallTo(() => filesystemAccess.ListNewFilesystemFiles(A<string>._, A<IEnumerable<string>>._, A<IEnumerable<string>>._, A<bool>._, A<IDatabaseAccess>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ImportNewFilesAsync_UserDeclines_DoesNothing()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(false);
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());

        await viewModel.ImportNewFilesCommand.ExecuteAsync(null);

        A.CallTo(() => dbAccess.InsertFile(A<string>._, A<string?>._, A<IFilesystemAccess>._, A<bool>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ImportNewFilesAsync_WithMissingDatabase_ShowsErrorAndDoesNotCreateBackup()
    {
        A.CallTo(() => dbAccessProvider.DbAccess).Returns(new NoDatabaseAccess());
        var backup = A.Fake<IFileBackup>();
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, backup);
        viewModel.SelectedFiles.Add(new NewFile("a.jpg", "2025-01-01"));

        await viewModel.ImportNewFilesCommand.ExecuteAsync(null);

        A.CallTo(() => dialogs.ShowErrorDialogAsync(Strings.FilesDatabaseUnavailable)).MustHaveHappenedOnceExactly();
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).MustNotHaveHappened();
        A.CallTo(() => backup.CreateBackup(A<string>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task RemoveFileListMethod_InvalidInput_ShowsError()
    {
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>())
        {
            RemoveFileList = "abc",
        };

        await viewModel.RemoveFileListMethodCommand.ExecuteAsync(null);

        A.CallTo(() => dialogs.ShowErrorDialogAsync(A<string>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RemoveFileListMethod_ValidInput_UserDeclines_DoesNotDelete()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(false);
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>())
        {
            RemoveFileList = "1;2",
        };

        await viewModel.RemoveFileListMethodCommand.ExecuteAsync(null);

        A.CallTo(() => dbAccessProvider.DbAccess.DeleteFile(A<int>._)).MustNotHaveHappened();
    }

    [Fact]
    public void ConfigUpdated_RefreshesDirectoryAndReadonlyState()
    {
        var config = new ConfigBuilder().Build();
        A.CallTo(() => configProvider.Config).Returns(config);
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());

        var updatedConfig = new ConfigBuilder { ReadOnly = true }.Build();
        A.CallTo(() => configProvider.Config).Returns(updatedConfig);
        A.CallTo(() => configProvider.FilePaths).Returns(new ApplicationFilePaths("/new-files", "/config.json", "/db.db"));

        Messenger.Send<ConfigUpdated>();

        Assert.Equal("/new-files", viewModel.SubdirToScan);
        Assert.True(viewModel.ReadOnly);
        Assert.False(viewModel.CanImportNewFiles);
    }

    [Fact]
    public async Task ScanNewFilesAsync_ConfirmedWithNoMatches_ShowsInfoAndClearsPreviousResults()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(true);
        A.CallTo(() => dialogs.ShowProgressDialogAsync(A<Action<IProgress<string>>>._))
            .Invokes((Action<IProgress<string>> work) => work(new Progress<string>(_ => { })))
            .Returns(Task.CompletedTask);
        A.CallTo(() => filesystemAccess.ListNewFilesystemFiles(A<string>._, A<IEnumerable<string>>._, A<IEnumerable<string>>._, A<bool>._, A<IDatabaseAccess>._))
            .Returns([]);

        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());
        viewModel.NewFiles.Add(new NewFile("old.jpg", "date"));
        viewModel.ImportResult = "old result";
        viewModel.ImportedFileList = "1";

        await viewModel.ScanNewFilesAsync("/files");

        Assert.Empty(viewModel.NewFiles);
        Assert.Equal(string.Empty, viewModel.ImportResult);
        Assert.Equal(string.Empty, viewModel.ImportedFileList);
        A.CallTo(() => dialogs.ShowInfoDialogAsync(A<string>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ScanNewFilesAsync_WithSkippedPaths_ShowsWarningAndKeepsAccessibleFiles()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(true);
        A.CallTo(() => dialogs.ShowProgressDialogAsync(A<Action<IProgress<string>>>._))
            .Invokes((Action<IProgress<string>> work) => work(new Progress<string>(_ => { })))
            .Returns(Task.CompletedTask);
        A.CallTo(() => filesystemAccess.ListNewFilesystemFiles(A<string>._, A<IEnumerable<string>>._, A<IEnumerable<string>>._, A<bool>._, A<IDatabaseAccess>._))
            .Returns(["a.jpg"]);
        A.CallTo(() => filesystemAccess.LastSkippedPaths).Returns(["blocked"]);
        var file = A.Fake<IFile>();
        A.CallTo(() => fileSystem.File).Returns(file);
        A.CallTo(() => file.GetLastWriteTime(A<string>._)).Returns(new DateTime(2026, 1, 2, 3, 4, 5));

        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());

        await viewModel.ScanNewFilesAsync("/files");

        Assert.Contains(viewModel.NewFiles, x => x.Path == "a.jpg");
        A.CallTo(() => dialogs.ShowWarningDialogAsync(A<string>.That.Contains("1"))).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ImportNewFilesAsync_BackupFails_ShowsErrorAndDoesNotInsert()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(true);
        var backup = A.Fake<IFileBackup>();
        A.CallTo(() => backup.CreateBackup(A<string>._)).Throws(new IOException("backup failed"));
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, backup);
        viewModel.SelectedFiles.Add(new NewFile("a.jpg", "date"));

        await viewModel.ImportNewFilesCommand.ExecuteAsync(null);

        A.CallTo(() => dialogs.ShowErrorDialogAsync(Strings.FilesUnableToCreateDatabaseBackup, A<Exception>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => dbAccess.InsertFile(A<string>._, A<string?>._, A<IFilesystemAccess>._, A<bool>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ImportNewFilesAsync_DataValidationFails_ShowsErrorAndKeepsSelectionInNewFiles()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(true);
        A.CallTo(() => dialogs.ShowProgressDialogAsync(A<Action<IProgress<string>>>._))
            .Invokes((Action<IProgress<string>> work) => work(new Progress<string>(_ => { })))
            .Returns(Task.CompletedTask);
        A.CallTo(() => dbAccess.GetLocations()).Returns([]);
        A.CallTo(() => dbAccess.InsertFile(A<string>._, A<string?>._, A<IFilesystemAccess>._, A<bool>._))
            .Throws(new DataValidationException("No such file"));
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>());
        var newFile = new NewFile("a.jpg", "date");
        viewModel.NewFiles.Add(newFile);
        viewModel.SelectedFiles.Add(newFile);

        await viewModel.ImportNewFilesCommand.ExecuteAsync(null);

        Assert.Contains(newFile, viewModel.NewFiles);
        A.CallTo(() => dialogs.ShowErrorDialogAsync("No such file")).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RemoveFileListMethod_ValidInput_UserConfirms_DeletesFilesAndShowsInfo()
    {
        A.CallTo(() => dialogs.ShowConfirmDialogAsync(A<string>._)).Returns(true);
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>())
        {
            RemoveFileList = "1;2",
        };

        await viewModel.RemoveFileListMethodCommand.ExecuteAsync(null);

        A.CallTo(() => dbAccess.DeleteFile(1)).MustHaveHappenedOnceExactly();
        A.CallTo(() => dbAccess.DeleteFile(2)).MustHaveHappenedOnceExactly();
        A.CallTo(() => dialogs.ShowInfoDialogAsync(A<string>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public void SearchImportedFileList_CallsCriteriaWithImportedIds()
    {
        var viewModel = new FilesViewModel(configProvider, dbAccessProvider, filesystemAccessProvider, dialogs, fileSystem, criteriaViewModel, A.Fake<IFileBackup>())
        {
            ImportedFileList = "1;2",
        };

        viewModel.SearchImportedFileListCommand.Execute(null);

        A.CallTo(() => criteriaViewModel.SearchForFilesAsync("1;2")).MustHaveHappenedOnceExactly();
    }
}
