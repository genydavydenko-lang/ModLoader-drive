using System.Windows;
using ModLoader.Core.Abstractions;

namespace ModLoader.UI.Services;

/// <summary>MessageBox-based prompts and confirmations.</summary>
public sealed class UserPromptService : IUserPromptService
{
    public bool Confirm(string title, string message) => Confirm(title, message, allowCancel: true);

    public bool Confirm(string title, string message, bool allowCancel)
    {
        var buttons = allowCancel ? MessageBoxButton.OKCancel : MessageBoxButton.OK;
        return MessageBox.Show(message, title, buttons, MessageBoxImage.Question) == MessageBoxResult.OK;
    }

    public void Info(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
}
