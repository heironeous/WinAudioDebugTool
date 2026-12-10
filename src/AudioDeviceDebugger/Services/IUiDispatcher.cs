using System.Windows.Threading;

namespace AudioDeviceDebugger.Services;

/// <summary>Thin UI-thread marshalling abstraction so ViewModels can be unit-tested without spinning up a WPF Dispatcher loop.</summary>
public interface IUiDispatcher
{
    void BeginInvoke(Action action);
    void BeginInvoke(DispatcherPriority priority, Action action);
}

/// <summary>Production <see cref="IUiDispatcher"/> backed by a WPF <see cref="Dispatcher"/>.</summary>
public sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public void BeginInvoke(Action action) => dispatcher.BeginInvoke(action);

    public void BeginInvoke(DispatcherPriority priority, Action action) => dispatcher.BeginInvoke(priority, action);
}
