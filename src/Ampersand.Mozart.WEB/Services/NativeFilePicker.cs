using System.Windows.Forms;

namespace Ampersand.Mozart.WEB.Services;

/// <summary>
/// Windows file dialog. Runs on a dedicated STA thread because the Blazor circuit is not STA.
/// </summary>
public sealed class NativeFilePicker
{
    public Task<IReadOnlyList<string>> PickProjectsAsync(string? initialDirectory = null) =>
        OnStaThreadAsync<IReadOnlyList<string>>(() =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Select project or solution",
                Filter = "Projects and solutions|*.sln;*.slnx;*.csproj;*.fsproj;*.vbproj|Solutions|*.sln;*.slnx|C# projects|*.csproj|All files|*.*",
                Multiselect = true,
                CheckFileExists = true,
                RestoreDirectory = true,
            };

            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                dialog.InitialDirectory = initialDirectory;
            }

            return dialog.ShowDialog() == DialogResult.OK ? dialog.FileNames : [];
        });

    public Task<string?> PickFolderAsync(string title) =>
        OnStaThreadAsync(() =>
        {
            using var dialog = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true };
            return dialog.ShowDialog() == DialogResult.OK ? dialog.SelectedPath : null;
        });

    private static Task<T> OnStaThreadAsync<T>(Func<T> show)
    {
        var tcs = new TaskCompletionSource<T>();

        var thread = new Thread(() =>
        {
            try
            {
                tcs.SetResult(show());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }
}
