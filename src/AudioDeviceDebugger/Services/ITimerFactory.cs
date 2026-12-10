using System.Windows.Threading;

namespace AudioDeviceDebugger.Services;

/// <summary>Thin UI timer abstraction so debounced refreshes and periodic flushes can be driven deterministically in unit tests.</summary>
public interface IUiTimer
{
    bool IsEnabled { get; }
    TimeSpan Interval { get; set; }
    event EventHandler? Tick;
    void Start();
    void Stop();
}

/// <summary>Creates <see cref="IUiTimer"/> instances bound to the UI dispatcher (or test fakes).</summary>
public interface ITimerFactory
{
    IUiTimer Create(TimeSpan interval, DispatcherPriority priority);
}

/// <summary>Production <see cref="ITimerFactory"/> backed by WPF <see cref="DispatcherTimer"/>.</summary>
public sealed class WpfTimerFactory(Dispatcher dispatcher) : ITimerFactory
{
    public IUiTimer Create(TimeSpan interval, DispatcherPriority priority) =>
        new WpfUiTimer(new DispatcherTimer(priority, dispatcher) { Interval = interval });

    private sealed class WpfUiTimer(DispatcherTimer inner) : IUiTimer
    {
        public bool IsEnabled => inner.IsEnabled;
        public TimeSpan Interval
        {
            get => inner.Interval;
            set => inner.Interval = value;
        }
        public event EventHandler? Tick
        {
            add => inner.Tick += value;
            remove => inner.Tick -= value;
        }
        public void Start() => inner.Start();
        public void Stop() => inner.Stop();
    }
}
