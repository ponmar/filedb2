using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileDB.Dialogs;
using FileDB.Export;
using FileDB.Infrastructure;
using FileDB.Lang;
using FileDB.Model;
using FileDB.Notifications;
using FileDB.Services;
using FileDBInterface.DatabaseAccess.SQLite;
using FileDBInterface.Model;
using FileDBInterface.Validators;
using Microsoft.Extensions.Logging;

namespace FileDB.ViewModels;

public partial class ToolsViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string BackupListHeader { get; set; } = string.Empty;
    public ObservableCollection<BackupFile> BackupFiles { get; } = [];

    [ObservableProperty]
    public partial string ImportedNoLongerApplicableFileList { get; set; } = string.Empty;
    public ObservableCollection<string> DabaseValidationErrors { get; } = [];

    [ObservableProperty]
    public partial string InvalidFileList { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MissingFilesList { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DatabaseExportDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ReadOnly { get; set; }

    private readonly IConfigProvider configProvider;
    private readonly IDatabaseAccessProvider dbAccessProvider;
    private readonly IFilesystemAccessProvider filesystemAccessProvider;
    private readonly IDialogs dialogs;
    private readonly IFileSystem fileSystem;
    private readonly IClipboardService clipboardService;
    private readonly INotificationManagement notificationManagement;
    private readonly IConfigUpdater configUpdater;
    private readonly IDatabaseCreator databaseCreator;
    private readonly IFileBackup fileBackup;

    public ToolsViewModel(IConfigProvider configProvider, IDatabaseAccessProvider dbAccessProvider, IFilesystemAccessProvider filesystemAccessProvider, IDialogs dialogs, IFileSystem fileSystem, IClipboardService clipboardService, INotificationManagement notificationManagement, IConfigUpdater configUpdater, IDatabaseCreator databaseCreator, IFileBackup fileBackup)
    {
        this.configProvider = configProvider;
        this.dbAccessProvider = dbAccessProvider;
        this.filesystemAccessProvider = filesystemAccessProvider;
        this.dialogs = dialogs;
        this.fileSystem = fileSystem;
        this.clipboardService = clipboardService;
        this.notificationManagement = notificationManagement;
        this.configUpdater = configUpdater;
        this.databaseCreator = databaseCreator;
        this.fileBackup = fileBackup;
        ReadOnly = configProvider.Config.ReadOnly;
        this.RegisterForEvent<ConfigUpdated>((x) =>
        {
            ReadOnly = configProvider.Config.ReadOnly;
        });
        ScanBackupFiles();
    }

    [RelayCommand]
    private async Task CreateDatabaseAsync()
    {
        var databasePath = configProvider.FilePaths.DatabasePath;

        if (fileSystem.File.Exists(databasePath))
        {
            await dialogs.ShowErrorDialogAsync(string.Format(Strings.ToolsCreateDatabaseFileAlreadyExists, databasePath));
            return;
        }

        if (await dialogs.ShowConfirmDialogAsync(string.Format(Strings.ToolsCreateDatabaseCreateDatabase, databasePath)))
        {
            try
            {
                databaseCreator.CreateDatabase(databasePath);
                await dialogs.ShowInfoDialogAsync(string.Format(Strings.ToolsCreateDatabaseCreated, databasePath));
                Messenger.Send<CloseModalDialogRequest>();
                notificationManagement.DismissNotifications<DatabaseMissingNotification>();

                var dbAccess = new SqLiteDatabaseAccess(databasePath, ServiceLocator.Resolve<ILoggerFactory>());
                configUpdater.UpdateDatabaseAccess(dbAccess);
            }
            catch (Exception e)
            {
                await dialogs.ShowErrorDialogAsync(e.Message);
            }
        }
    }

    [RelayCommand]
    private async Task CreateDatabaseBackupAsync()
    {
        try
        {
            await dialogs.ShowProgressDialogAsync(progress =>
            {
                progress.Report(Strings.ToolsRunning);
                fileBackup.CreateBackup(configProvider.FilePaths.DatabasePath);
            });
            await dialogs.ShowInfoDialogAsync(Strings.ToolsCreateBackupResult);
            ScanBackupFiles();

            notificationManagement.DismissNotifications<DatabaseBackupMissingNotification>();
            notificationManagement.DismissNotifications<DatabaseBackupTooLongTimeAgoNotification>();
        }
        catch (IOException e)
        {
            await dialogs.ShowErrorDialogAsync(e.Message);
        }
    }

    private void ScanBackupFiles()
    {
        BackupFiles.Clear();

        if (fileSystem.Directory.Exists(configProvider.FilePaths.FilesRootDir))
        {
            foreach (var backupFile in fileBackup.ListAvailableBackupFiles(configProvider.FilePaths.DatabasePath).OrderByDescending(x => x.Timestamp))
            {
                BackupFiles.Add(backupFile);
            }

            BackupListHeader = BackupFiles.Count > 0 ? Strings.ToolsDatabaseBackupFilesLabel : Strings.ToolsDatabaseBackupNoFilesFound;
        }
        else
        {
            BackupListHeader = Strings.ToolsBackupDatabaseDirectoryDoesNotExist;
        }
    }

    [RelayCommand]
    private async Task FindImportedNoLongerApplicableFilesAsync()
    {
        var blacklistedFilePathPatterns = configProvider.Config.BlacklistedFilePathPatterns.Split(";");
        var whitelistedFilePathPatterns = configProvider.Config.WhitelistedFilePathPatterns.Split(";");
        List<FileModel> notApplicableFiles = [];
        await dialogs.ShowProgressDialogAsync((progress, cancellationToken) =>
        {
            progress.Report(Strings.ToolsRunning);
            foreach (var file in dbAccessProvider.DbAccess.GetFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!filesystemAccessProvider.FilesystemAccess.PathIsApplicable(file.Path, blacklistedFilePathPatterns, whitelistedFilePathPatterns, configProvider.Config.IncludeHiddenDirectories))
                {
                    notApplicableFiles.Add(file);
                }
            }
        });
        ImportedNoLongerApplicableFileList = Utils.CreateFileList(notApplicableFiles);
        await dialogs.ShowInfoDialogAsync(string.Format(Strings.ToolsFoundNotApplicableFilesCountFilesThatNowShouldBeFiltered, notApplicableFiles.Count));
    }

    [RelayCommand]
    private void CopyImportedNoLongerApplicableFilesList()
    {
        clipboardService.SetTextAsync(ImportedNoLongerApplicableFileList);
    }

    [RelayCommand]
    private async Task DatabaseValidationAsync()
    {
        DabaseValidationErrors.Clear();

        var filesValidator = new FileModelValidator();
        List<FileModel> invalidFiles = [];
        await dialogs.ShowProgressDialogAsync((progress, cancellationToken) =>
        {
            progress.Report(Strings.ToolsRunning);
            foreach (var file in dbAccessProvider.DbAccess.GetFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = filesValidator.Validate(file);
                if (!result.IsValid)
                {
                    foreach (var error in result.Errors)
                    {
                        DabaseValidationErrors.Add(string.Format(Strings.ToolsDatabaseValidationFileError, file.Id, error.ErrorMessage));
                    }
                    invalidFiles.Add(file);
                }
            }
            InvalidFileList = Utils.CreateFileList(invalidFiles);

            var personValidator = new PersonModelValidator();
            foreach (var person in dbAccessProvider.DbAccess.GetPersons())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = personValidator.Validate(person);
                if (!result.IsValid)
                {
                    foreach (var error in result.Errors)
                    {
                        DabaseValidationErrors.Add(string.Format(Strings.ToolsDatabaseValidationPersonError, person.Id, error.ErrorMessage));
                    }
                }
            }

            var locationValidator = new LocationModelValidator();
            foreach (var location in dbAccessProvider.DbAccess.GetLocations())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = locationValidator.Validate(location);
                if (!result.IsValid)
                {
                    foreach (var error in result.Errors)
                    {
                        DabaseValidationErrors.Add(string.Format(Strings.ToolsDatabaseValidationLocationError, location.Id, error.ErrorMessage));
                    }
                }
            }

            var tagValidator = new TagModelValidator();
            foreach (var tag in dbAccessProvider.DbAccess.GetTags())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = tagValidator.Validate(tag);
                if (!result.IsValid)
                {
                    foreach (var error in result.Errors)
                    {
                        DabaseValidationErrors.Add(string.Format(Strings.ToolsDatabaseValidationTagError, tag.Id, error.ErrorMessage));
                    }
                }
            }
        });

        var resultText = DabaseValidationErrors.Count > 0 ? string.Format(Strings.ToolsDabaseValidationErrorsFound, DabaseValidationErrors.Count) : Strings.ToolsDatabaseValidationNoErrorsFound;
        await dialogs.ShowInfoDialogAsync(resultText);
        OnPropertyChanged(nameof(DabaseValidationErrors));
    }

    [RelayCommand]
    private async Task CopyInvalidFileListAsync()
    {
        await clipboardService.SetTextAsync(InvalidFileList);
        await dialogs.ShowInfoDialogAsync(Strings.ToolsFileListCopiedToClipboard);
    }

    [RelayCommand]
    private async Task FileFinderAsync()
    {
        List<FileModel> missingFiles = [];
        await dialogs.ShowProgressDialogAsync((progress, cancellationToken) =>
        {
            progress.Report(Strings.ToolsRunning);
            foreach (var file in filesystemAccessProvider.FilesystemAccess.GetFilesMissingInFilesystem(dbAccessProvider.DbAccess.GetFiles()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                missingFiles.Add(file);
            }
        });
        var result = missingFiles.Count == 0 ? Strings.ToolsNoMissingFilesFound : string.Format(Strings.ToolsMissingFilesFound, missingFiles.Count);
        await dialogs.ShowInfoDialogAsync(result);
        MissingFilesList = Utils.CreateFileList(missingFiles);
    }

    [RelayCommand]
    private async Task CopyFileFinderResultAsync()
    {
        await clipboardService.SetTextAsync(MissingFilesList);
        await dialogs.ShowInfoDialogAsync(Strings.ToolsFileListCopiedToClipboard);
    }

    [RelayCommand]
    private async Task BrowseDatabaseExportDirectoryAsync()
    {
        var initialPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        var selectedDir = await dialogs.ShowBrowseExistingDirectoryDialogAsync(Strings.ToolsBrowseDatabaseExportDir, initialPath);
        DatabaseExportDirectory = selectedDir ?? string.Empty;
    }

    [RelayCommand]
    private async Task DatabaseExportAsync()
    {
        if (!fileSystem.Directory.Exists(DatabaseExportDirectory))
        {
            await dialogs.ShowErrorDialogAsync(Strings.ToolsDatabaseExportNoSuchDirectory);
            return;
        }

        if (fileSystem.Directory.GetFileSystemEntries(DatabaseExportDirectory).Length > 0)
        {
            await dialogs.ShowErrorDialogAsync(Strings.ToolsDatabaseExportSpecifiedDirectoryIsNotEmpty);
            return;
        }

        try
        {
            var persons = dbAccessProvider.DbAccess.GetPersons().ToList();
            var locations = dbAccessProvider.DbAccess.GetLocations().ToList();
            var tags = dbAccessProvider.DbAccess.GetTags().ToList();
            var files = dbAccessProvider.DbAccess.GetFiles().ToList();
            await dialogs.ShowProgressDialogAsync(progress =>
            {
                progress.Report(Strings.ToolsRunning);
                var exporter = new DatabaseExportHandler(DatabaseExportDirectory, fileSystem);
                exporter.Export(persons, locations, tags, files);
            });
            await dialogs.ShowInfoDialogAsync(string.Format(Strings.ToolsDatabaseExportResult, persons.Count, locations.Count, tags.Count, files.Count));
        }
        catch (Exception e)
        {
            await dialogs.ShowErrorDialogAsync(e.Message);
        }
    }

    [ObservableProperty]
    public partial string FileIdsInput { get; set; } = string.Empty;

    [RelayCommand]
    private async Task ReloadExifForFilesAsync()
    {
        if (!Utils.TryParseFileIds(FileIdsInput, out var fileIds))
        {
            await dialogs.ShowErrorDialogAsync("No valid file ids specified.");
            return;
        }

        var ids = fileIds!.ToList();

        if (!await dialogs.ShowConfirmDialogAsync(Strings.CategorizationReloadMetaData))
        {
            return;
        }

        var errors = new List<string>();
        int success = 0;
        await dialogs.ShowProgressDialogAsync((progress, cancellationToken) =>
        {
            var total = ids.Count;
            var i = 0;
            foreach (var id in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                i++;
                progress.Report(string.Format(Strings.ToolsReloadExifProgress, i, total, id));
                try
                {
                    dbAccessProvider.DbAccess.UpdateFileFromMetaData(id, filesystemAccessProvider.FilesystemAccess);
                    Messenger.Send<FileEdited>();
                    success++;
                }
                catch (Exception e)
                {
                    errors.Add($"{id}: {e.Message}");
                }
            }
        });

        var summary = string.Format(Strings.ToolsReloadExifUpdatedSummary, success, ids.Count);
        if (errors.Count > 0)
        {
            summary += "\n" + string.Format(Strings.ToolsReloadExifErrorsHeader, string.Join("\n", errors));
        }

        await dialogs.ShowInfoDialogAsync(summary);
    }
}



