using System.Windows.Input;
using System.Windows.Threading;

namespace ArcAndOffice.Security;

public interface ISessionTimeoutMonitor
{
    /// <summary>Raised once after the user has been idle for <see cref="IdleLimit"/>. Raised on the UI thread.</summary>
    event EventHandler? TimedOut;

    TimeSpan IdleLimit { get; }

    /// <summary>Starts counting idle time from now.</summary>
    void Start();

    void Stop();

    /// <summary>Called on every keystroke or mouse action.</summary>
    void Touch();
}

/// <summary>Locks the app after a stretch with no keyboard or mouse use.</summary>
public sealed class SessionTimeoutMonitor : ISessionTimeoutMonitor, IDisposable
{
    private readonly TimeProvider _time;
    private readonly DispatcherTimer _timer;
    private DateTime _lastActivityUtc;
    private bool _running;

    public SessionTimeoutMonitor(TimeProvider time, TimeSpan? idleLimit = null)
    {
        _time = time;
        IdleLimit = idleLimit ?? DefaultIdleLimit();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += (_, _) => Check();
    }

    /// <summary>Set this environment variable to change the idle limit in minutes (e.g. 0.2 to try the lock screen).</summary>
    public const string IdleMinutesVariable = "ARCANDOFFICE_IDLE_MINUTES";

    private static TimeSpan DefaultIdleLimit() =>
        double.TryParse(Environment.GetEnvironmentVariable(IdleMinutesVariable),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes > 0
            ? TimeSpan.FromMinutes(minutes)
            : TimeSpan.FromMinutes(15);

    public event EventHandler? TimedOut;

    public TimeSpan IdleLimit { get; }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>Counts any keyboard or mouse action in the app as activity.</summary>
    public void WatchInput() => InputManager.Current.PreProcessInput += (_, e) =>
    {
        if (e.StagingItem.Input is KeyboardEventArgs or MouseEventArgs) Touch();
    };

    public void Start()
    {
        _lastActivityUtc = Now;
        _running = true;
        _timer.Start();
    }

    public void Stop()
    {
        _running = false;
        _timer.Stop();
    }

    public void Touch()
    {
        if (_running) _lastActivityUtc = Now;
    }

    /// <summary>Compares the idle time with the limit. Called by the timer; public so tests can drive it.</summary>
    public void Check()
    {
        if (!_running || Now - _lastActivityUtc < IdleLimit) return;
        Stop();
        TimedOut?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _timer.Stop();
}
