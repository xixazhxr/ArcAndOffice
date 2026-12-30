using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>One row of the activity log as shown on screen (the time in the viewer's local time zone).</summary>
public sealed record ActivityRow(string When, string Username, string Action, string? Details)
{
    public static ActivityRow From(AuditLogEntry e) =>
        new(e.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), e.Username, e.Action, e.Details);
}

/// <summary>Who signed in, who changed accounts, and when. Read-only: entries cannot be edited here.</summary>
public partial class ActivityLogViewModel : ObservableObject, INavigationAware
{
    private const int MaxRows = 500;

    private readonly IAuditService _audit;
    private readonly IDialogService _dialogs;

    public ActivityLogViewModel(IAuditService audit, IDialogService dialogs)
    {
        _audit = audit;
        _dialogs = dialogs;
    }

    public ObservableCollection<ActivityRow> Entries { get; } = new();

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _summary = string.Empty;

    partial void OnSearchTextChanged(string value) => _ = LoadAsync();

    public Task OnNavigatedToAsync(object? parameter) => LoadAsync();

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var rows = await _audit.GetRecentAsync(MaxRows, SearchText);
            Entries.Clear();
            foreach (var row in rows.Select(ActivityRow.From)) Entries.Add(row);
            Summary = rows.Count == MaxRows
                ? $"Showing the newest {MaxRows} entries. Use the search box to narrow them down."
                : $"{rows.Count} entr{(rows.Count == 1 ? "y" : "ies")}.";
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not load the activity log", ex.Message);
        }
    }
}
