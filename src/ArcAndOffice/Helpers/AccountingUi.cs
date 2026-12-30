using System.IO;
using ArcAndOffice.Accounting;
using ArcAndOffice.Files;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.Helpers;

/// <summary>Shared by the Account Management pages: reporting problems in words, and attaching supporting documents.</summary>
public sealed class AccountingUi
{
    /// <summary>"Financial Documents" in the seeded Company Documents categories.</summary>
    public const int FinancialCategoryId = 4;

    private readonly IDialogService _dialogs;
    private readonly ICompanyFileService _files;
    private readonly ICurrentUser _user;

    public AccountingUi(IDialogService dialogs, ICompanyFileService files, ICurrentUser user)
    {
        _dialogs = dialogs;
        _files = files;
        _user = user;
    }

    public bool CanAttach => _user.Has(Permission.UploadFiles);

    /// <summary>Runs an action; problems the person can act on are shown in a dialog instead of crashing the page.</summary>
    public async Task<bool> RunAsync(string title, Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (Exception ex) when (ex is AccountingRuleException or FileRuleException or PermissionDeniedException
                                       or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await _dialogs.ShowErrorAsync(title, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Lets the person choose a receipt, bill or bank slip and files it in Company Documents under "Financial Documents".
    /// Returns the new document's id and name, or null if they cancelled or the file was refused (the reason is shown).
    /// </summary>
    public async Task<(int Id, string Name)?> AttachAsync(string description)
    {
        var path = _dialogs.ShowOpenFileDialog("Choose a receipt or supporting document", FileRules.DialogFilter);
        if (path is null) return null;

        (int, string)? result = null;
        await RunAsync("Could not attach the document", async () =>
        {
            var entry = await _files.UploadAsync(new FileUploadRequest(path, Path.GetFileNameWithoutExtension(path), FinancialCategoryId, description));
            result = (entry.File.Id, entry.File.Name);
        });
        return result;
    }

    /// <summary>Opens a read-only copy of an attached document in the person's usual program.</summary>
    public Task OpenAsync(int fileId) => RunAsync("Could not open the document", async () =>
        _dialogs.OpenWithShell(await _files.PrepareForPreviewAsync(fileId)));
}
