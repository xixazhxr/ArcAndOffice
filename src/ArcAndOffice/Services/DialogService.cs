using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using WpfUiMessageBox = Wpf.Ui.Controls.MessageBox;
using WpfUiMessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace ArcAndOffice.Services;

/// <summary>Abstracts every UI dialog so view models stay testable and free of WPF types.</summary>
public interface IDialogService
{
    Task ShowInfoAsync(string title, string message);
    Task ShowErrorAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "Yes", string cancelText = "Cancel");
    string? ShowSaveFileDialog(string title, string filter, string defaultFileName);
    string? ShowOpenFileDialog(string title, string filter, string? initialDirectory = null);
    string? ShowFolderDialog(string title);

    /// <summary>Asks for a line of text (a reason, for example). Returns null if the person cancels.</summary>
    Task<string?> PromptAsync(string title, string message, string confirmText = "OK");
    void OpenWithShell(string path);

    /// <summary>Puts text on the clipboard. Returns false when another program is holding the clipboard.</summary>
    bool CopyToClipboard(string text);

    /// <summary>
    /// Sends a file to the printer through the program that handles its type. Returns false if that program has no print
    /// command, in which case the file is opened instead so the person can print from there (Ctrl+P).
    /// </summary>
    bool PrintFile(string path);
}

public class DialogService : IDialogService
{
    public async Task ShowInfoAsync(string title, string message)
    {
        var box = new WpfUiMessageBox
        {
            Title = title,
            Content = message,
            CloseButtonText = "OK",
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = false,
        };
        await box.ShowDialogAsync();
    }

    public async Task ShowErrorAsync(string title, string message)
    {
        var box = new WpfUiMessageBox
        {
            Title = title,
            Content = message,
            CloseButtonText = "Close",
            CloseButtonAppearance = Wpf.Ui.Controls.ControlAppearance.Danger,
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = false,
        };
        await box.ShowDialogAsync();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "Yes", string cancelText = "Cancel")
    {
        var box = new WpfUiMessageBox
        {
            Title = title,
            Content = message,
            PrimaryButtonText = confirmText,
            PrimaryButtonAppearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            CloseButtonText = cancelText,
            IsSecondaryButtonEnabled = false,
        };
        return await box.ShowDialogAsync() == WpfUiMessageBoxResult.Primary;
    }

    public string? ShowSaveFileDialog(string title, string filter, string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            AddExtension = true,
            OverwritePrompt = true
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? ShowOpenFileDialog(string title, string filter, string? initialDirectory = null)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (initialDirectory is not null && Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public async Task<string?> PromptAsync(string title, string message, string confirmText = "OK")
    {
        var input = new System.Windows.Controls.TextBox { MinWidth = 340, MaxLength = 500, Margin = new System.Windows.Thickness(0, 10, 0, 0) };
        var content = new System.Windows.Controls.StackPanel();
        content.Children.Add(new System.Windows.Controls.TextBlock { Text = message, TextWrapping = System.Windows.TextWrapping.Wrap, MaxWidth = 420 });
        content.Children.Add(input);

        var box = new WpfUiMessageBox
        {
            Title = title,
            Content = content,
            PrimaryButtonText = confirmText,
            PrimaryButtonAppearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            CloseButtonText = "Cancel",
            IsSecondaryButtonEnabled = false,
        };
        box.Loaded += (_, _) => input.Focus();
        return await box.ShowDialogAsync() == WpfUiMessageBoxResult.Primary ? input.Text : null;
    }

    public string? ShowFolderDialog(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public void OpenWithShell(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public bool PrintFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { Verb = "print", UseShellExecute = true, CreateNoWindow = true });
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            OpenWithShell(path);   // no print command registered for this program: show it instead
            return false;
        }
    }

    public bool CopyToClipboard(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;   // the clipboard was busy; the caller shows the text on screen anyway
        }
    }
}
