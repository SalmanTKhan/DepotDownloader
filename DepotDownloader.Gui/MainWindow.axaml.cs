using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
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
            if (attached != null) attached.ClearSecretInput -= ClearSecret;
            attached = DataContext as DownloadViewModel;
            if (attached != null) attached.ClearSecretInput += ClearSecret;
            ClearSecret(this, EventArgs.Empty);
        };
        Closed += (_, _) =>
        {
            if (attached != null) attached.ClearSecretInput -= ClearSecret;
            ClearSecret(this, EventArgs.Empty);
        };
        Closing += (_, args) =>
        {
            if (DataContext is DownloadViewModel vm && vm.IsBusy)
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

    private async void StartDownload(object? sender, RoutedEventArgs e) => await ViewModel.StartAsync();
    private async void QueryBuild(object? sender, RoutedEventArgs e) => await ViewModel.StartAsync(listBuilds: true);
    private async void CancelDownload(object? sender, RoutedEventArgs e) => await ViewModel.CancelAsync();
    private void ForceStop(object? sender, RoutedEventArgs e) => ViewModel.ForceStop();
}
