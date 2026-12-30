using System.Diagnostics;
using System.Windows;

namespace ArcAndOffice.Services;

/// <summary>Closing and reopening the application, used when a restored database has to be picked up.</summary>
public interface IAppLifetime
{
    void Restart();
}

public sealed class AppLifetime : IAppLifetime
{
    public const string WaitForProcessArgument = "--wait-for-pid";

    /// <summary>Starts a new copy of the app that waits for this one to exit (so the database file is free), then closes this one.</summary>
    public void Restart()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("The program's own path is not known.");
        Process.Start(new ProcessStartInfo(exe, $"{WaitForProcessArgument} {Environment.ProcessId}") { UseShellExecute = true });
        Application.Current.Shutdown();
    }

    /// <summary>At start-up: if told to wait for a previous copy, waits (up to 15 seconds) for it to finish.</summary>
    public static void WaitForPreviousCopy(string[] args)
    {
        var i = Array.IndexOf(args, WaitForProcessArgument);
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
        try
        {
            using var previous = Process.GetProcessById(pid);
            previous.WaitForExit(15_000);
        }
        catch (ArgumentException)
        {
            // it has already gone
        }
    }
}
