using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileDB.Dialogs;
using FileDB.Extensions;
using FileDB.Infrastructure;
using FileDB.Lang;
using FileDB.Model;
using FileDB.Services;
using FileDB.Validators;
using FileDBInterface.Exceptions;
using FileDBInterface.Extensions;
using FileDBInterface.FilesystemAccess;
using FileDBInterface.Model;
using FileDBInterface.Utils;

namespace FileDB.ViewModels;

public record NewFile(string Path, string DateModified);

public partial class FilesViewModel : ObservableValidator
{
    [ObservableProperty]
    public partial string SubdirToScan { get; set; }
    public ObservableCollection<NewFile> NewFiles { get; } = [];

    public ObservableCollection<NewFile> SelectedFiles { get; } = [];

    public bool? AllFilesSelected => NewFiles.Count == 0 || SelectedFiles.Count == 0
        ? false
        : SelectedFiles.Count == NewFiles.Count ? true : null;

    [ObservableProperty]
    public partial string ImportResult { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ImportedFileList { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Required")]
    [IsFileIdsText(ErrorMessage = "Format error")]
    public partial string RemoveFileList { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool FindFileMetadata { get; set; } = true;

    [ObservableProperty]
    public partial bool ReadOnly { get; set; }

    public bool CanImportNewFiles => !ReadOnly && DatabaseAvailable && SelectedFiles.Count > 0;

    private readonly IConfigProvider configProvider;
    private readonly IDatabaseAccessProvider dbAccessProvider;
    private readonly IFilesystemAccessProvider filesystemAccessProvider;
    private readonly IDialogs dialogs;
    private readonly IFileSystem fileSystem;
    private readonly ICriteriaViewModel criteriaViewModel;
    private readonly IFileBackup fileBackup;
    private bool DatabaseAvailable => dbAccessProvider.DbAccess is not NoDatabaseAccess;

    public FilesViewModel(IConfigProvider configProvider, IDatabaseAccessProvider dbAccessProvider, IFilesystemAccessProvider filesystemAccessProvider, IDialogs dialogs, IFileSystem fileSystem, ICriteriaViewModel criteriaViewModel, IFileBackup fileBackup)
    {
        this.configProvider = configProvider;
        this.dbAccessProvider = dbAccessProvider;
        this.filesystemAccessProvider = filesystemAccessProvider;
        this.dialogs = dialogs;
        this.fileSystem = fileSystem;
        this.criteriaViewModel = criteriaViewModel;
        this.fileBackup = fileBackup;
        SubdirToScan = configProvider.FilePaths.FilesRootDir;
        ReadOnly = configProvider.Config.ReadOnly;
        SelectedFiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanImportNewFiles));
            OnPropertyChanged(nameof(AllFilesSelected));
        };
        NewFiles.CollectionChanged += OnNewFilesCollectionChanged;

        this.RegisterForEvent<ConfigUpdated>((x) =>
        {
            SubdirToScan = configProvider.FilePaths.FilesRootDir;
            ReadOnly = configProvider.Config.ReadOnly;
            OnPropertyChanged(nameof(CanImportNewFiles));
        });

        ValidateAllProperties();
    }

    partial void OnReadOnlyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanImportNewFiles));
    }

    private void OnNewFilesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            SelectedFiles.Clear();
        }
        else if (e.Action != NotifyCollectionChangedAction.Move && e.OldItems is not null)
        {
            foreach (NewFile file in e.OldItems)
            {
                SelectedFiles.Remove(file);
            }
        }

        OnPropertyChanged(nameof(AllFilesSelected));
        ToggleAllFilesSelectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task BrowseSubDirectoryAsync()
    {
        var selectedDir = await dialogs.ShowBrowseExistingSubDirectoryDialogAsync(Strings.FilesSelectASubDirectory, configProvider.FilePaths.FilesRootDir);
        if (selectedDir is not null)
        {
            SubdirToScan = Path.Combine(configProvider.FilePaths.FilesRootDir, selectedDir);
        }
    }

    [RelayCommand]
    private async Task ScanNewFilesAsync()
    {
        await ScanNewFilesAsync(configProvider.FilePaths.FilesRootDir);
    }

    [RelayCommand]
    private async Task ScanNewFilesInDirectoryAsync()
    {
        if (!SubdirToScan.HasContent())
        {
            await dialogs.ShowErrorDialogAsync(Strings.FilesNoDirectorySpecified);
            return;
        }
        if (!filesystemAccessProvider.FilesystemAccess.FileSystem.Directory.Exists(SubdirToScan))
        {
            await dialogs.ShowErrorDialogAsync(Strings.FilesSpecifiedDirectoryDoesNotExist);
            return;
        }
        if (!FilesystemPathUtils.IsSameOrDescendant(SubdirToScan, configProvider.FilePaths.FilesRootDir))
        {
            await dialogs.ShowErrorDialogAsync(string.Format(Strings.FilesSpecifiedDirectoryIsNotWithinTheConfiguredFilesRootDirectory, configProvider.FilePaths.FilesRootDir));
            return;
        }
        await ScanNewFilesAsync(SubdirToScan);
    }

    public async Task ScanNewFilesAsync(string pathToScan)
    {
        if (!await dialogs.ShowConfirmDialogAsync(string.Format(Strings.FilesFindAllFiles, pathToScan)))
        {
            return;
        }

        NewFiles.Clear();
        ImportResult = string.Empty;
        ImportedFileList = string.Empty;

        var blacklistedFilePathPatterns = configProvider.Config.BlacklistedFilePathPatterns.Split(";");
        var whitelistedFilePathPatterns = configProvider.Config.WhitelistedFilePathPatterns.Split(";");
        List<string> skippedPaths = [];

        await dialogs.ShowProgressDialogAsync(progress =>
        {
            progress.Report(Strings.FilesScanning);

            foreach (var internalFilePath in filesystemAccessProvider.FilesystemAccess.ListNewFilesystemFiles(pathToScan, blacklistedFilePathPatterns, whitelistedFilePathPatterns, configProvider.Config.IncludeHiddenDirectories, dbAccessProvider.DbAccess))
            {
                var dateModified = TryGetDateModified(internalFilePath);
                if (dateModified is null)
                {
                    skippedPaths.Add(internalFilePath);
                    continue;
                }

                Dispatcher.UIThread.Invoke(() =>
                {
                    NewFiles.Add(new NewFile(internalFilePath, dateModified));
                });
                progress.Report(string.Format(Strings.FilesScanningNewFiles, NewFiles.Count));
            }

            skippedPaths.AddRange(filesystemAccessProvider.FilesystemAccess.LastSkippedPaths ?? []);

            Dispatcher.UIThread.Invoke(async () =>
            {
                OnPropertyChanged(nameof(NewFiles));

                if (skippedPaths.Count > 0)
                {
                    await dialogs.ShowWarningDialogAsync(string.Format(Strings.FilesSkippedPathsDuringScan, skippedPaths.Distinct().Count()));
                }

                if (NewFiles.Count == 0)
                {
                    await dialogs.ShowInfoDialogAsync(string.Format(Strings.FilesNoNewFilesFound, configProvider.FilePaths.FilesRootDir));
                }
                else
                {
                    SelectAll();
                }
            });
        });
    }

    private bool CanToggleAllFilesSelection() => NewFiles.Count > 0;

    [RelayCommand(CanExecute = nameof(CanToggleAllFilesSelection))]
    private void ToggleAllFilesSelection()
    {
        if (AllFilesSelected == true)
        {
            SelectNone();
        }
        else
        {
            SelectAll();
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        SelectedFiles.Clear();
        foreach (var file in NewFiles)
        {
            SelectedFiles.Add(file);
        }
    }

    [RelayCommand]
    private void SelectNone()
    {
        SelectedFiles.Clear();
    }

    [RelayCommand]
    private async Task ImportNewFilesAsync()
    {
        if (!DatabaseAvailable)
        {
            await dialogs.ShowErrorDialogAsync(Strings.FilesDatabaseUnavailable);
            return;
        }

        if (!await dialogs.ShowConfirmDialogAsync(string.Format(Strings.FilesAddMetaDataFromFiles, SelectedFiles.Count)))
        {
            return;
        }

        try
        {
            fileBackup.CreateBackup(configProvider.FilePaths.DatabasePath);
        }
        catch (Exception e)
        {
            await dialogs.ShowErrorDialogAsync(Strings.FilesUnableToCreateDatabaseBackup, e);
            return;
        }

        DataValidationException? validationException = null;

        await dialogs.ShowProgressDialogAsync(progress =>
        {
            var locations = dbAccessProvider.DbAccess.GetLocations();

            try
            {
                List<FileModel> addedFiles = [];

                var counter = 1;
                foreach (var fileToAdd in SelectedFiles)
                {
                    progress.Report(string.Format(Strings.FilesAddingFile, counter, SelectedFiles.Count));
                    Thread.Sleep(1000);

                    var newFileId = dbAccessProvider.DbAccess.InsertFile(fileToAdd.Path, null, filesystemAccessProvider.FilesystemAccess, FindFileMetadata);

                    var importedFile = dbAccessProvider.DbAccess.GetFileById(newFileId);

                    if (importedFile is not null)
                    {
                        addedFiles.Add(importedFile);

                        if (importedFile.Position is not null && configProvider.Config.FileToLocationMaxDistance > 0.5)
                        {
                            var (lat, lon) = DatabaseParsing.ParseFilesPosition(importedFile.Position)!.Value;

                            foreach (var locationWithPosition in locations.Where(x => x.Position is not null))
                            {
                                var locationPos = DatabaseParsing.ParseFilesPosition(locationWithPosition.Position)!.Value;
                                var distance = LatLonUtils.CalculateDistance(lat, lon, locationPos.lat, locationPos.lon);
                                if (distance < configProvider.Config.FileToLocationMaxDistance)
                                {
                                    dbAccessProvider.DbAccess.InsertFileLocation(importedFile.Id, locationWithPosition.Id);
                                }
                            }
                        }
                    }

                    counter++;
                }

                Dispatcher.UIThread.Invoke(() =>
                {
                    ImportedFileList = Utils.CreateFileList(addedFiles);
                    ImportResult = addedFiles.Count > 0 ? string.Format(Strings.FilesFilesAdded, addedFiles.Count) : string.Empty;

                    foreach (var selectedFile in SelectedFiles.ToList())
                    {
                        NewFiles.Remove(selectedFile);
                    }
                });
            }
            catch (DataValidationException e)
            {
                validationException = e;
            }
        });

        if (validationException is not null)
        {
            await dialogs.ShowErrorDialogAsync(validationException.Message);
        }
    }

    [RelayCommand]
    private void SearchImportedFileList() => criteriaViewModel.SearchForFilesAsync(ImportedFileList);

    [RelayCommand]
    private void AddImportedFileListSearchFilter() => criteriaViewModel.AddFileListSearchFilter(ImportedFileList);

    [RelayCommand]
    private async Task RemoveFileListMethodAsync()
    {
        if (!Utils.TryParseFileIds(RemoveFileList, out var fileIds))
        {
            await dialogs.ShowErrorDialogAsync(Strings.FilesNoFileIdsSpecified);
            return;
        }

        if (await dialogs.ShowConfirmDialogAsync(string.Format(Strings.FilesRemoveMetaDataFor, fileIds!.Count())))
        {
            fileIds!.ToList().ForEach(x => dbAccessProvider.DbAccess.DeleteFile(x));
            await dialogs.ShowInfoDialogAsync(string.Format(Strings.FilesFilesRemoved, fileIds!.Count()));
        }
    }

    private string GetDateModified(string internalPath)
    {
        var path = filesystemAccessProvider.FilesystemAccess.ToAbsolutePath(internalPath);
        var dateModified = fileSystem.File.GetLastWriteTime(path);
        return dateModified.ToDateAndTime();
    }

    private string? TryGetDateModified(string internalPath)
    {
        try
        {
            return GetDateModified(internalPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException or PathTooLongException)
        {
            return null;
        }
    }
}
