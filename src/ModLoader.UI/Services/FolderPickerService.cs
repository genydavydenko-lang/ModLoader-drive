using System.IO;
using Microsoft.Win32;

namespace ModLoader.UI.Services;

/// <summary>Shows the system folder selection dialog.</summary>
public interface IFolderPickerService
{
    string? PickFolder(string? initialDirectory);
}

public sealed class FolderPickerService : IFolderPickerService
{
    public string? PickFolder(string? initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку BeamNG.drive",
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
