using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using System.ComponentModel;
using Avalonia.Platform.Storage;

namespace DepotDownloader.Gui;

public partial class MainWindow : Window
{
    private DownloadViewModel ViewModel => (DownloadViewModel)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
        DownloadViewModel? attached = null;
        DataContextChanged += (_, _) =>
        {
            if (attached != null)
            {
                attached.ClearSecretInput -= ClearSecret;
                attached.PropertyChanged -= AuthenticationChanged;
            }
            attached = DataContext as DownloadViewModel;
            if (attached != null)
            {
                attached.ClearSecretInput += ClearSecret;
                attached.PropertyChanged += AuthenticationChanged;
            }
            ClearSecret(this, EventArgs.Empty);
        };
        Closed += (_, _) =>
        {
            if (attached != null)
            {
                attached.ClearSecretInput -= ClearSecret;
                attached.PropertyChanged -= AuthenticationChanged;
            }
            ClearSecret(this, EventArgs.Empty);
            attached?.Dispose();
        };
        Closing += (_, args) =>
        {
            if (DataContext is DownloadViewModel vm && (vm.IsBusy || vm.QueueRunning))
            {
                args.Cancel = true;
                vm.SetMessage("Cancel the active job and wait for it to stop before closing.");
            }
        };
    }

    private async void BrowseCli(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select DepotDownloader executable or DLL",
                AllowMultiple = false
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path && ViewModel.CanEdit)
                ViewModel.CliPath = path;
        }
        catch (Exception)
        {
            ViewModel.SetMessage("Unable to open the file picker. Enter the CLI path manually.");
        }
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select installation directory",
                AllowMultiple = false
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path && ViewModel.CanEdit)
                ViewModel.Directory = path;
        }
        catch (Exception)
        {
            ViewModel.SetMessage("Unable to open the folder picker. Enter the directory manually.");
        }
    }

    private void AuthenticationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not DownloadViewModel vm) return;
        if (e.PropertyName == nameof(DownloadViewModel.HasPrompt) && vm.HasPrompt)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!vm.HasPrompt) return;
                this.FindControl<Border>("AuthPromptPanel")?.BringIntoView();
                this.FindControl<TextBox>("SecretInput")?.Focus();
            }, DispatcherPriority.Background);
        }
        else if (e.PropertyName == nameof(DownloadViewModel.HasQr) && vm.HasQr)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (vm.HasQr) this.FindControl<Border>("QrPanel")?.BringIntoView();
            }, DispatcherPriority.Background);
        }
    }

    private void ClearSecret(object? sender, EventArgs e)
    {
        if (this.FindControl<TextBox>("SecretInput") is { } input)
            input.Text = "";
    }

    private async Task SubmitSecretAsync()
    {
        if (!ViewModel.CanRespond) return;
        var input = this.FindControl<TextBox>("SecretInput");
        if (input == null) return;
        var secret = input.Text ?? "";
        input.Text = "";
        await ViewModel.RespondAsync(secret);
    }

    private async void SubmitSecret(object? sender, RoutedEventArgs e) => await SubmitSecretAsync();
    private async void SecretKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SubmitSecretAsync();
    }

    private void SaveProfile(object? sender, RoutedEventArgs e) => ViewModel.SaveProfile(false);
    private void UpdateProfile(object? sender, RoutedEventArgs e) => ViewModel.SaveProfile(true);
    private void LoadProfile(object? sender, RoutedEventArgs e) => ViewModel.LoadProfile();
    private void DuplicateProfile(object? sender, RoutedEventArgs e) => ViewModel.DuplicateProfile();
    private void RemoveProfile(object? sender, RoutedEventArgs e) => ViewModel.RemoveProfile();
    private void SaveSettings(object? sender, RoutedEventArgs e) => ViewModel.SaveSettings();
    private void EnqueueProfile(object? sender, RoutedEventArgs e) => ViewModel.EnqueueProfile();
    private void EnqueueCurrent(object? sender, RoutedEventArgs e) => ViewModel.EnqueueCurrent();
    private async void RunQueue(object? sender, RoutedEventArgs e) => await ViewModel.RunQueueAsync();
    private void LoadJob(object? sender, RoutedEventArgs e) => ViewModel.LoadJob();
    private void RetryJob(object? sender, RoutedEventArgs e) => ViewModel.RetryJob();
    private void MoveJobUp(object? sender, RoutedEventArgs e) => ViewModel.MoveJob(-1);
    private void MoveJobDown(object? sender, RoutedEventArgs e) => ViewModel.MoveJob(1);
    private void RemoveJob(object? sender, RoutedEventArgs e) => ViewModel.RemoveJob();
    private void ClearHistory(object? sender, RoutedEventArgs e) => ViewModel.ClearHistory();

    private async void StartDownload(object? sender, RoutedEventArgs e) => await ViewModel.StartAsync();
    private async void QueryBuild(object? sender, RoutedEventArgs e) => await ViewModel.StartAsync(listBuilds: true);
    private async void CancelDownload(object? sender, RoutedEventArgs e) => await ViewModel.CancelAsync();
    private void ForceStop(object? sender, RoutedEventArgs e) => ViewModel.ForceStop();
}
