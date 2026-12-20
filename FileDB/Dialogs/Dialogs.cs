using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using FileDB.Lang;
using FileDB.ViewModels.Dialogs;
using FileDB.ViewModels.Search;
using FileDB.Views.Dialogs;
using FileDB.Views.Search.File;
using FileDBInterface.FilesystemAccess;
using FileDBInterface.Model;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using MsBox.Avalonia;
using MsBox.Avalonia.Enums;

namespace FileDB.Dialogs;

[ExcludeFromCodeCoverage]
public class Dialogs(ILoggerFactory loggerFactory) : IDialogs
{
    private readonly ILogger logger = loggerFactory.CreateLogger<Dialogs>();

    public async Task ShowInfoDialogAsync(string message)
    {
        await ShowMessageBoxAsync(message, ButtonEnum.Ok, Icon.Info);
    }

    public async Task ShowWarningDialogAsync(string message)
    {
        await ShowMessageBoxAsync(message, ButtonEnum.Ok, Icon.Warning);
    }

    public async Task ShowErrorDialogAsync(string message)
    {
        await ShowMessageBoxAsync(message, ButtonEnum.Ok, Icon.Error);
    }
    
    public async Task ShowErrorDialogAsync(string message, Exception e)
    {
        await ShowErrorDialogAsync($"{message}\n\nException: {e.Message}");
    }

    public async Task ShowErrorDialogAsync(IEnumerable<string> messages)
    {
        await ShowErrorDialogAsync(string.Join('\n', messages));
    }

    public async Task ShowErrorDialogAsync(ValidationResult validationResult)
    {
        await ShowErrorDialogAsync(validationResult.Errors.Select(x => x.ErrorMessage));
    }

    public async Task<bool> ShowConfirmDialogAsync(string question)
    {
        var result = await ShowMessageBoxAsync(question, ButtonEnum.YesNo, Icon.Question);
        return result == ButtonResult.Yes;
    }

    public static Window? GetParentWindow()
    {
        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktopApp ? desktopApp.MainWindow : null;
    }

    public async Task ShowProgressDialogAsync(Action<IProgress<string>> work)
    {
        var parent = GetParentWindow();
        if (parent is not null)
        {
            var splash = new SplashWindow();

            splash.Loaded += (_, args) =>
            {
                var worker = new BackgroundWorker();
                var progress = new Progress<string>(x => splash.Text.Text = x);
                worker.DoWork += (s, workerArgs) => work(progress);
                worker.RunWorkerCompleted += async (s, workerArgs) =>
                {
                    splash.Close();
                    await ShowProgressErrorAsync(workerArgs.Error);
                };
                worker.RunWorkerAsync();
            };

            await splash.ShowDialog(parent);
        }
    }

    public async Task ShowProgressDialogAsync(Action<IProgress<string>, CancellationToken> work)
    {
        var parent = GetParentWindow();
        if (parent is not null)
        {
            var cts = new CancellationTokenSource();
            var splash = new SplashWindow();
            splash.EnableCancellation(cts);

            splash.Loaded += (_, args) =>
            {
                var worker = new BackgroundWorker();
                var progress = new Progress<string>(x => splash.Text.Text = x);
                worker.DoWork += (s, workerArgs) => work(progress, cts.Token);
                worker.RunWorkerCompleted += async (s, workerArgs) =>
                {
                    splash.Close();
                    if (workerArgs.Error is OperationCanceledException)
                    {
                        return;
                    }

                    await ShowProgressErrorAsync(workerArgs.Error);
                };
                worker.RunWorkerAsync();
            };

            await splash.ShowDialog(parent);
        }
    }

    public async Task<string?> ShowBrowseExistingDirectoryDialogAsync(string title)
    {
        return await ShowBrowseExistingDirectoryDialogAsync(title, string.Empty);
    }

    public async Task<string?> ShowBrowseExistingDirectoryDialogAsync(string title, string initialDirectory)
    {
        var parent = GetParentWindow();
        if (parent is null)
        {
            throw new NotSupportedException();
        }

        var topLevel = TopLevel.GetTopLevel(parent);
        if (topLevel is null)
        {
            throw new NotSupportedException();
        }
        var suggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(initialDirectory);

        var files = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = suggestedStartLocation,
            AllowMultiple = false,
        });

        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    public async Task<string?> ShowBrowseExistingSubDirectoryDialogAsync(string title, string rootDirectory)
    {
        var selectedDir = await ShowBrowseExistingDirectoryDialogAsync(title, rootDirectory);
        if (selectedDir is null || !FilesystemPathUtils.IsSameOrDescendant(selectedDir, rootDirectory))
        {
            return null;
        }

        return FilesystemPathUtils.ToRelativeInternalPath(selectedDir, rootDirectory);
    }

    public async Task<string?> ShowSaveFileDialogAsync(string title, string suggestedFileName, string extension, string extensionDescription)
    {
        var parent = GetParentWindow();
        if (parent is null)
        {
            throw new NotSupportedException();
        }

        var topLevel = TopLevel.GetTopLevel(parent);
        if (topLevel is null)
        {
            throw new NotSupportedException();
        }

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = extension,
            FileTypeChoices =
            [
                new FilePickerFileType(extensionDescription)
                {
                    Patterns = [$"*.{extension}"]
                }
            ]
        });

        return file?.Path.LocalPath;
    }

    public async Task<PersonModel?> ShowAddPersonDialogAsync(int? personId = null, string? personName = null)
    {
        var window = new AddPersonWindow(personId, personName);
        await ShowDialog(window);
        return ((AddPersonViewModel)window.DataContext!).AffectedPerson;
    }

    public async Task<LocationModel?> ShowAddLocationDialogAsync(int ?locationId = null, string? locationName = null)
    {
        var window = new AddLocationWindow(locationId, locationName);
        await ShowDialog(window);
        return ((AddLocationViewModel)window.DataContext!).AffectedLocation;
    }

    public async Task<TagModel?> ShowAddTagDialogAsync(int? tagId = null, string? tagName = null)
    {
        var window = new AddTagWindow(tagId, tagName);
        await ShowDialog(window);
        return ((AddTagViewModel)window.DataContext!).AffectedTag;
    }

    public async Task ShowExportSearchResultDialogAsync(SearchResult searchResult)
    {
        var window = new ExportSearchResultWindow();
        var viewModel = (ExportSearchResultViewModel)window.DataContext!;
        viewModel.SearchResult = searchResult;
        await ShowDialog(window);
    }

    public void ShowPresentationWindow(string title)
    {
        var parent = GetParentWindow();
        if (parent is null)
        {
            return;
        }

        var window = new PresentationWindow
        {
            Title = string.Format(title, Utils.ApplicationName, Utils.GetVersionString())
        };
        window.Show(parent);
    }

    private static async Task<ButtonResult> ShowMessageBoxAsync(string message, ButtonEnum buttons, Icon icon)
    {
        var box = MessageBoxManager.GetMessageBoxStandard(Utils.ApplicationName, message, buttons, icon, null, WindowStartupLocation.CenterOwner);
        var parent = GetParentWindow();
        if (parent is not null)
        {
            return await box.ShowWindowDialogAsync(parent);
        }
        else
        {
            return await box.ShowWindowAsync();
        }
    }

    private static async Task ShowDialog(Window window)
    {
        var parent = GetParentWindow();
        if (parent is not null)
        {
            await window.ShowDialog(parent);
        }
    }

    private async Task ShowProgressErrorAsync(Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        logger.LogError(exception, "Progress dialog work failed");
        await ShowErrorDialogAsync(Strings.ProgressDialogOperationFailed, exception);
    }
}
