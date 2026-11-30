using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

public interface IDeviceTopologyService
{
    /// <summary>The parts of the endpoint's device topology, jack first (see <see cref="DeviceTopologyReader"/>).</summary>
    Task<IReadOnlyList<TopologyPart>> ReadAsync(string endpointId, bool isOutput);

    /// <summary>Sets a volume node's level (every channel), or switches an AGC / mute / loudness node.</summary>
    Task ApplyAsync(string endpointId, bool isOutput, HardwareControl control);
}

/// <summary>Device topology reads and writes on a pool (MTA) thread: the topology objects are created and used there
/// (lesson 3). Each call walks the topology afresh, so nothing is held between calls.</summary>
public sealed class DeviceTopologyService : IDeviceTopologyService
{
    public Task<IReadOnlyList<TopologyPart>> ReadAsync(string endpointId, bool isOutput) =>
        Task.Run(() => DeviceTopologyReader.Read(endpointId, isOutput));

    public Task ApplyAsync(string endpointId, bool isOutput, HardwareControl control) =>
        Task.Run(() =>
        {
            if (control.Kind == TopologyControlKind.Volume)
            {
                DeviceTopologyReader.SetLevel(endpointId, isOutput, control.GlobalId, control.LevelDb);
            }
            else
            {
                DeviceTopologyReader.SetEnabled(endpointId, isOutput, control.GlobalId, control.Kind, control.Enabled);
            }
        });
}
