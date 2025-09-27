using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SimPEAly
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SimPEAly
{
    public enum MtpModuleState
    {
        Stopped,
        Idle,
        Starting,
        Running,
        Holding,
        Held,
        Restarting,
        Completing,
        Completed,
        Stopping,
        Aborting,
        Aborted,
        Clearing
    }

    public static class MtpModuleStateExtensions
    {
        private static readonly IReadOnlyDictionary<MtpModuleState, IReadOnlyCollection<MtpModuleState>> AllowedTransitions =
            new Dictionary<MtpModuleState, IReadOnlyCollection<MtpModuleState>>
            {
                [MtpModuleState.Stopped] = new[] { MtpModuleState.Starting, MtpModuleState.Idle },
                [MtpModuleState.Idle] = new[] { MtpModuleState.Starting, MtpModuleState.Stopped },
                [MtpModuleState.Starting] = new[] { MtpModuleState.Running, MtpModuleState.Stopping, MtpModuleState.Aborting },
                [MtpModuleState.Running] = new[] { MtpModuleState.Holding, MtpModuleState.Completing, MtpModuleState.Stopping, MtpModuleState.Aborting },
                [MtpModuleState.Holding] = new[] { MtpModuleState.Held, MtpModuleState.Aborting },
                [MtpModuleState.Held] = new[] { MtpModuleState.Restarting, MtpModuleState.Aborting, MtpModuleState.Stopping },
                [MtpModuleState.Restarting] = new[] { MtpModuleState.Running, MtpModuleState.Aborting },
                [MtpModuleState.Completing] = new[] { MtpModuleState.Completed, MtpModuleState.Aborting },
                [MtpModuleState.Completed] = new[] { MtpModuleState.Stopped, MtpModuleState.Starting },
                [MtpModuleState.Stopping] = new[] { MtpModuleState.Stopped, MtpModuleState.Aborting },
                [MtpModuleState.Aborting] = new[] { MtpModuleState.Aborted },
                [MtpModuleState.Aborted] = new[] { MtpModuleState.Clearing },
                [MtpModuleState.Clearing] = new[] { MtpModuleState.Stopped }
            };

        public static bool CanTransitionTo(this MtpModuleState current, MtpModuleState target)
        {
            if (current == target)
            {
                return true;
            }

            return AllowedTransitions.TryGetValue(current, out var options) && options.Contains(target);
        }

        public static bool IsStable(this MtpModuleState state)
        {
            return state is MtpModuleState.Stopped
                or MtpModuleState.Idle
                or MtpModuleState.Running
                or MtpModuleState.Held
                or MtpModuleState.Completed
                or MtpModuleState.Aborted;
        }

        public static string ToDisplayName(this MtpModuleState state)
        {
            return state switch
            {
                MtpModuleState.Stopped => "Stopped",
                MtpModuleState.Idle => "Idle",
                MtpModuleState.Starting => "Starting",
                MtpModuleState.Running => "Running",
                MtpModuleState.Holding => "Holding",
                MtpModuleState.Held => "Held",
                MtpModuleState.Restarting => "Restarting",
                MtpModuleState.Completing => "Completing",
                MtpModuleState.Completed => "Completed",
                MtpModuleState.Stopping => "Stopping",
                MtpModuleState.Aborting => "Aborting",
                MtpModuleState.Aborted => "Aborted",
                MtpModuleState.Clearing => "Clearing",
                _ => state.ToString()
            };
        }
    }

    public enum MtpCommand
    {
        Start,
        Hold,
        Resume,
        Stop,
        Complete,
        Abort,
        Reset
    }

    public sealed class MtpSignalDescriptor
    {
        public MtpSignalDescriptor(AmlOpcUaItem item, string deviceId, string moduleId, string portId, string signalRole, string correlationGroup, double correlationFactor)
        {
            Item = item ?? throw new ArgumentNullException(nameof(item));
            DeviceId = deviceId;
            ModuleId = moduleId;
            PortId = portId;
            SignalRole = signalRole;
            CorrelationGroup = correlationGroup;
            CorrelationFactor = correlationFactor;
        }

        public AmlOpcUaItem Item { get; }
        public string DeviceId { get; }
        public string ModuleId { get; }
        public string PortId { get; }
        public string SignalRole { get; }
        public string CorrelationGroup { get; }
        public double CorrelationFactor { get; }
    }

    public sealed class MtpPortDescriptor
    {
        private readonly List<MtpSignalDescriptor> _signals = new();

        public MtpPortDescriptor(string id, string name)
        {
            Id = id;
            Name = name;
        }

        public string Id { get; }
        public string Name { get; }
        public IReadOnlyList<MtpSignalDescriptor> Signals => _signals;

        internal void AddSignal(MtpSignalDescriptor descriptor) => _signals.Add(descriptor);
    }

    public sealed class MtpModuleDescriptor
    {
        private readonly List<MtpPortDescriptor> _ports = new();

        public MtpModuleDescriptor(string id, string name, string deviceId, string stateNodeId, string commandGroup, MtpModuleState initialState)
        {
            Id = id;
            Name = name;
            DeviceId = deviceId;
            StateNodeId = stateNodeId;
            CommandGroup = commandGroup;
            InitialState = initialState;
        }

        public string Id { get; }
        public string Name { get; }
        public string DeviceId { get; }
        public string StateNodeId { get; }
        public string CommandGroup { get; }
        public MtpModuleState InitialState { get; }
        public IReadOnlyList<MtpPortDescriptor> Ports => _ports;

        internal void AddPort(MtpPortDescriptor port) => _ports.Add(port);
    }

    public sealed class MtpDeviceDescriptor
    {
        private readonly List<MtpModuleDescriptor> _modules = new();

        public MtpDeviceDescriptor(string id, string name)
        {
            Id = id;
            Name = name;
        }

        public string Id { get; }
        public string Name { get; }
        public IReadOnlyList<MtpModuleDescriptor> Modules => _modules;

        internal void AddModule(MtpModuleDescriptor module) => _modules.Add(module);
    }

    public sealed class MtpModel
    {
        public MtpModel(
            IReadOnlyList<MtpDeviceDescriptor> devices,
            IReadOnlyDictionary<string, MtpModuleDescriptor> modulesById,
            IReadOnlyDictionary<string, MtpSignalDescriptor> signalsByIdentifier)
        {
            Devices = devices;
            ModulesById = modulesById;
            SignalsByIdentifier = signalsByIdentifier;
        }

        public IReadOnlyList<MtpDeviceDescriptor> Devices { get; }
        public IReadOnlyDictionary<string, MtpModuleDescriptor> ModulesById { get; }
        public IReadOnlyDictionary<string, MtpSignalDescriptor> SignalsByIdentifier { get; }

        public bool TryGetModule(string moduleId, out MtpModuleDescriptor? module)
        {
            return ModulesById.TryGetValue(moduleId, out module);
        }
    }

    public interface IMtpModuleController
    {
        MtpModel Model { get; }

        MtpModuleState GetState(string moduleId);

        bool TryExecuteCommand(string moduleId, MtpCommand command, string? clientId, out string? error);
    }

    public static class MtpModelBuilder
    {
        public static MtpModel Build(IEnumerable<AmlOpcUaItem> items)
        {
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }

            var itemList = items.Where(i => i != null).ToList();
            var devices = new Dictionary<string, DeviceBuilder>(StringComparer.OrdinalIgnoreCase);
            var modulesById = new Dictionary<string, MtpModuleDescriptor>(StringComparer.OrdinalIgnoreCase);
            var signalsByIdentifier = new Dictionary<string, MtpSignalDescriptor>(StringComparer.OrdinalIgnoreCase);
            var correlationIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in itemList)
            {
                if (string.IsNullOrWhiteSpace(item.Identifier))
                {
                    continue;
                }

                var deviceId = SanitizeIdentifier(item.Device) ?? DeriveDeviceId(item);
                var moduleId = SanitizeIdentifier(item.Module) ?? DeriveModuleId(item);
                var portId = SanitizeIdentifier(item.Port) ?? DerivePortId(item);
                var signalRole = string.IsNullOrWhiteSpace(item.SignalRole) ? item.Name : item.SignalRole!;
                var correlationGroup = SanitizeIdentifier(item.CorrelationGroup) ?? moduleId;
                var correlationFactor = item.CorrelationFactor ?? DeriveCorrelationFactor(correlationGroup, correlationIndex);
                var commandGroup = SanitizeIdentifier(item.CommandGroup) ?? moduleId;

                if (!devices.TryGetValue(deviceId, out var deviceBuilder))
                {
                    deviceBuilder = new DeviceBuilder(deviceId, BuildDisplayName(deviceId));
                    devices[deviceId] = deviceBuilder;
                }

                var stateNodeId = !string.IsNullOrWhiteSpace(item.StateNodeId)
                    ? SanitizeIdentifier(item.StateNodeId)
                    : null;

                var moduleBuilder = deviceBuilder.GetOrCreateModule(moduleId, BuildDisplayName(moduleId), stateNodeId, commandGroup);
                var portBuilder = moduleBuilder.GetOrCreatePort(portId, BuildDisplayName(portId));

                var descriptor = new MtpSignalDescriptor(item, deviceId, moduleId, portId, signalRole, correlationGroup, correlationFactor);
                portBuilder.AddSignal(descriptor);
                signalsByIdentifier[item.Identifier] = descriptor;
            }

            foreach (var deviceBuilder in devices.Values)
            {
                var device = deviceBuilder.Build();
                foreach (var module in device.Modules)
                {
                    modulesById[module.Id] = module;
                }
            }

            var devicesList = devices.Values
                .Select(builder => builder.Build())
                .ToList();

            return new MtpModel(devicesList, modulesById, signalsByIdentifier);
        }

        private static string DeriveDeviceId(AmlOpcUaItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.Device))
            {
                return SanitizeIdentifier(item.Device)!;
            }

            if (!string.IsNullOrWhiteSpace(item.Namespace))
            {
                var lastPart = item.Namespace.Split(':').LastOrDefault()?.Trim();
                if (!string.IsNullOrWhiteSpace(lastPart))
                {
                    return SanitizeIdentifier(lastPart)!;
                }
            }

            return "Device1";
        }

        private static string DeriveModuleId(AmlOpcUaItem item)
        {
            var source = item.Module ?? item.PerformanceTag ?? item.Name ?? item.Identifier;
            if (string.IsNullOrWhiteSpace(source))
            {
                return "Module";
            }

            foreach (var separator in new[] { ".", "_", "-" })
            {
                if (source.Contains(separator, StringComparison.Ordinal))
                {
                    source = source.Split(new[] { separator }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? source;
                    break;
                }
            }

            return SanitizeIdentifier(source) ?? "Module";
        }

        private static string DerivePortId(AmlOpcUaItem item)
        {
            var name = (item.Port ?? item.Name ?? string.Empty).ToLowerInvariant();

            if (name.Contains("temperature") || name.Contains("pressure") || name.Contains("flow") || name.Contains("level"))
            {
                return "ProcessMeasurements";
            }

            if (name.Contains("setpoint") || name.Contains("command") || name.Contains("mode") || name.Contains("control"))
            {
                return "Control";
            }

            if (name.Contains("alarm") || name.Contains("fault") || name.Contains("status"))
            {
                return "Diagnostics";
            }

            return "General";
        }

        private static double DeriveCorrelationFactor(string group, IDictionary<string, int> correlationIndex)
        {
            if (!correlationIndex.TryGetValue(group, out var index))
            {
                index = 0;
            }

            correlationIndex[group] = index + 1;

            return index switch
            {
                0 => 1.0,
                1 => 0.85,
                2 => 0.7,
                _ => Math.Max(0.2, 1.0 - index * 0.1)
            };
        }

        private static string BuildDisplayName(string identifier)
        {
            var builder = new StringBuilder(identifier.Length);
            var previousWasSeparator = true;

            foreach (var ch in identifier)
            {
                if (ch == '_' || ch == '-' || ch == ':')
                {
                    builder.Append(' ');
                    previousWasSeparator = true;
                }
                else if (previousWasSeparator)
                {
                    builder.Append(char.ToUpperInvariant(ch));
                    previousWasSeparator = false;
                }
                else
                {
                    builder.Append(char.ToLowerInvariant(ch));
                }
            }

            return builder.Length == 0 ? identifier : builder.ToString();
        }

        private static string? SanitizeIdentifier(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var trimmed = value.Trim();
            var builder = new StringBuilder(trimmed.Length);

            foreach (var ch in trimmed)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    builder.Append(ch);
                }
                else if (ch is ' ' or '-' or ':' or '.')
                {
                    builder.Append('_');
                }
            }

            var result = builder.ToString().Trim('_');
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }

        private sealed class DeviceBuilder
        {
            private readonly Dictionary<string, ModuleBuilder> _modules = new(StringComparer.OrdinalIgnoreCase);

            public DeviceBuilder(string id, string name)
            {
                Id = id;
                Name = name;
            }

            public string Id { get; }
            public string Name { get; }

            public ModuleBuilder GetOrCreateModule(string id, string name, string? stateNodeId, string commandGroup)
            {
                if (!_modules.TryGetValue(id, out var moduleBuilder))
                {
                    moduleBuilder = new ModuleBuilder(id, name, Id, stateNodeId ?? $"State:{id}", commandGroup);
                    _modules[id] = moduleBuilder;
                }
                else if (!string.IsNullOrWhiteSpace(stateNodeId))
                {
                    moduleBuilder.TryUpdateStateNode(stateNodeId);
                }

                return moduleBuilder;
            }

            public MtpDeviceDescriptor Build()
            {
                var device = new MtpDeviceDescriptor(Id, Name);
                foreach (var module in _modules.Values.Select(m => m.Build()))
                {
                    device.AddModule(module);
                }

                return device;
            }
        }

        private sealed class ModuleBuilder
        {
            private readonly Dictionary<string, PortBuilder> _ports = new(StringComparer.OrdinalIgnoreCase);
            private string _stateNodeId;

            public ModuleBuilder(string id, string name, string deviceId, string stateNodeId, string commandGroup)
            {
                Id = id;
                Name = name;
                DeviceId = deviceId;
                _stateNodeId = stateNodeId;
                CommandGroup = commandGroup;
            }

            public string Id { get; }
            public string Name { get; }
            public string DeviceId { get; }
            public string CommandGroup { get; }

            public PortBuilder GetOrCreatePort(string id, string name)
            {
                if (!_ports.TryGetValue(id, out var portBuilder))
                {
                    portBuilder = new PortBuilder(id, name);
                    _ports[id] = portBuilder;
                }

                return portBuilder;
            }

            public void TryUpdateStateNode(string stateNodeId)
            {
                if (string.IsNullOrWhiteSpace(stateNodeId))
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(_stateNodeId) || _stateNodeId.StartsWith("State:", StringComparison.OrdinalIgnoreCase))
                {
                    _stateNodeId = stateNodeId;
                }
            }

            public MtpModuleDescriptor Build()
            {
                var module = new MtpModuleDescriptor(Id, Name, DeviceId, _stateNodeId, CommandGroup, MtpModuleState.Stopped);
                foreach (var port in _ports.Values.Select(p => p.Build()))
                {
                    module.AddPort(port);
                }

                return module;
            }
        }

        private sealed class PortBuilder
        {
            private readonly List<MtpSignalDescriptor> _signals = new();

            public PortBuilder(string id, string name)
            {
                Id = id;
                Name = name;
            }

            public string Id { get; }
            public string Name { get; }

            public void AddSignal(MtpSignalDescriptor descriptor)
            {
                _signals.Add(descriptor);
            }

            public MtpPortDescriptor Build()
            {
                var port = new MtpPortDescriptor(Id, Name);
                foreach (var signal in _signals)
                {
                    port.AddSignal(signal);
                }

                return port;
            }
        }
    }
}

    public static class MtpModelBuilder
    {
        public static MtpModel Build(IEnumerable<AmlOpcUaItem> items)
        {
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }

            var itemList = items.Where(i => i != null).ToList();
            var devices = new Dictionary<string, DeviceBuilder>(StringComparer.OrdinalIgnoreCase);
            var modulesById = new Dictionary<string, MtpModuleDescriptor>(StringComparer.OrdinalIgnoreCase);
            var signalsByIdentifier = new Dictionary<string, MtpSignalDescriptor>(StringComparer.OrdinalIgnoreCase);
            var correlationIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in itemList)
            {
                if (string.IsNullOrWhiteSpace(item.Identifier))
                {
                    continue;
                }

                var deviceId = SanitizeIdentifier(item.Device) ?? DeriveDeviceId(item);
                var moduleId = SanitizeIdentifier(item.Module) ?? DeriveModuleId(item);
                var portId = SanitizeIdentifier(item.Port) ?? DerivePortId(item);
                var signalRole = string.IsNullOrWhiteSpace(item.SignalRole) ? item.Name : item.SignalRole!;
                var correlationGroup = SanitizeIdentifier(item.CorrelationGroup) ?? moduleId;
                var correlationFactor = item.CorrelationFactor ?? DeriveCorrelationFactor(correlationGroup, correlationIndex);
                var commandGroup = SanitizeIdentifier(item.CommandGroup) ?? moduleId;

                if (!devices.TryGetValue(deviceId, out var deviceBuilder))
                {
                    deviceBuilder = new DeviceBuilder(deviceId, BuildDisplayName(deviceId));
                    devices[deviceId] = deviceBuilder;
                }

                var stateNodeId = !string.IsNullOrWhiteSpace(item.StateNodeId)
                    ? SanitizeIdentifier(item.StateNodeId)
                    : null;

                var moduleBuilder = deviceBuilder.GetOrCreateModule(moduleId, BuildDisplayName(moduleId), stateNodeId, commandGroup);
                var portBuilder = moduleBuilder.GetOrCreatePort(portId, BuildDisplayName(portId));

                var descriptor = new MtpSignalDescriptor(item, deviceId, moduleId, portId, signalRole, correlationGroup, correlationFactor);
                portBuilder.AddSignal(descriptor);
                signalsByIdentifier[item.Identifier] = descriptor;
            }

            foreach (var deviceBuilder in devices.Values)
            {
                var device = deviceBuilder.Build();
                foreach (var module in device.Modules)
                {
                    modulesById[module.Id] = module;
                }
            }

            var devicesList = devices.Values
                .Select(builder => builder.Build())
                .ToList();

            return new MtpModel(devicesList, modulesById, signalsByIdentifier);
        }

        private static string DeriveDeviceId(AmlOpcUaItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.Device))
            {
                return SanitizeIdentifier(item.Device)!;
            }

            if (!string.IsNullOrWhiteSpace(item.Namespace))
            {
                var lastPart = item.Namespace.Split(':').LastOrDefault()?.Trim();
                if (!string.IsNullOrWhiteSpace(lastPart))
                {
                    return SanitizeIdentifier(lastPart)!;
                }
            }

            return "Device1";
        }

        private static string DeriveModuleId(AmlOpcUaItem item)
        {
            var source = item.Module ?? item.PerformanceTag ?? item.Name ?? item.Identifier;
            if (string.IsNullOrWhiteSpace(source))
            {
                return "Module";
            }

            foreach (var separator in new[] { ".", "_", "-" })
            {
                if (source.Contains(separator, StringComparison.Ordinal))
                {
                    source = source.Split(new[] { separator }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? source;
                    break;
                }
            }

            return SanitizeIdentifier(source) ?? "Module";
        }

        private static string DerivePortId(AmlOpcUaItem item)
        {
            var name = (item.Port ?? item.Name ?? string.Empty).ToLowerInvariant();

            if (name.Contains("temperature") || name.Contains("pressure") || name.Contains("flow") || name.Contains("level"))
            {
                return "ProcessMeasurements";
            }

            if (name.Contains("setpoint") || name.Contains("command") || name.Contains("mode") || name.Contains("control"))
            {
                return "Control";
            }

            if (name.Contains("alarm") || name.Contains("fault") || name.Contains("status"))
            {
                return "Diagnostics";
            }

            return "General";
        }

        private static double DeriveCorrelationFactor(string group, IDictionary<string, int> correlationIndex)
        {
            if (!correlationIndex.TryGetValue(group, out var index))
            {
                index = 0;
            }

            correlationIndex[group] = index + 1;

            return index switch
            {
                0 => 1.0,
                1 => 0.85,
                2 => 0.7,
                _ => Math.Max(0.2, 1.0 - index * 0.1)
            };
        }

        private static string BuildDisplayName(string identifier)
        {
            var builder = new StringBuilder(identifier.Length);
            var previousWasSeparator = true;

            foreach (var ch in identifier)
            {
                if (ch == '_' || ch == '-' || ch == ':')
                {
                    builder.Append(' ');
                    previousWasSeparator = true;
                }
                else if (previousWasSeparator)
                {
                    builder.Append(char.ToUpperInvariant(ch));
                    previousWasSeparator = false;
                }
                else
                {
                    builder.Append(char.ToLowerInvariant(ch));
                }
            }

            return builder.Length == 0 ? identifier : builder.ToString();
        }

        private static string? SanitizeIdentifier(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var trimmed = value.Trim();
            var builder = new StringBuilder(trimmed.Length);

            foreach (var ch in trimmed)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    builder.Append(ch);
                }
                else if (ch is ' ' or '-' or ':' or '.')
                {
                    builder.Append('_');
                }
            }

            var result = builder.ToString().Trim('_');
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }

        private sealed class DeviceBuilder
        {
            private readonly Dictionary<string, ModuleBuilder> _modules = new(StringComparer.OrdinalIgnoreCase);

            public DeviceBuilder(string id, string name)
            {
                Id = id;
                Name = name;
            }

            public string Id { get; }
            public string Name { get; }

            public ModuleBuilder GetOrCreateModule(string id, string name, string? stateNodeId, string commandGroup)
            {
                if (!_modules.TryGetValue(id, out var moduleBuilder))
                {
                    moduleBuilder = new ModuleBuilder(id, name, Id, stateNodeId ?? $"State:{id}", commandGroup);
                    _modules[id] = moduleBuilder;
                }
                else if (!string.IsNullOrWhiteSpace(stateNodeId))
                {
                    moduleBuilder.TryUpdateStateNode(stateNodeId);
                }

                return moduleBuilder;
            }

            public MtpDeviceDescriptor Build()
            {
                var device = new MtpDeviceDescriptor(Id, Name);
                foreach (var module in _modules.Values.Select(m => m.Build()))
                {
                    device.AddModule(module);
                }

                return device;
            }
        }

        private sealed class ModuleBuilder
        {
            private readonly Dictionary<string, PortBuilder> _ports = new(StringComparer.OrdinalIgnoreCase);
            private string _stateNodeId;

            public ModuleBuilder(string id, string name, string deviceId, string stateNodeId, string commandGroup)
            {
                Id = id;
                Name = name;
                DeviceId = deviceId;
                _stateNodeId = stateNodeId;
                CommandGroup = commandGroup;
            }

            public string Id { get; }
            public string Name { get; }
            public string DeviceId { get; }
            public string CommandGroup { get; }

            public PortBuilder GetOrCreatePort(string id, string name)
            {
                if (!_ports.TryGetValue(id, out var portBuilder))
                {
                    portBuilder = new PortBuilder(id, name);
                    _ports[id] = portBuilder;
                }

                return portBuilder;
            }

            public void TryUpdateStateNode(string stateNodeId)
            {
                if (string.IsNullOrWhiteSpace(stateNodeId))
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(_stateNodeId) || _stateNodeId.StartsWith("State:", StringComparison.OrdinalIgnoreCase))
                {
                    _stateNodeId = stateNodeId;
                }
            }

            public MtpModuleDescriptor Build()
            {
                var module = new MtpModuleDescriptor(Id, Name, DeviceId, _stateNodeId, CommandGroup, MtpModuleState.Stopped);
                foreach (var port in _ports.Values.Select(p => p.Build()))
                {
                    module.AddPort(port);
                }

                return module;
            }
        }

        private sealed class PortBuilder
        {
            private readonly List<MtpSignalDescriptor> _signals = new();

            public PortBuilder(string id, string name)
            {
                Id = id;
                Name = name;
            }

            public string Id { get; }
            public string Name { get; }

            public void AddSignal(MtpSignalDescriptor descriptor)
            {
                _signals.Add(descriptor);
            }

            public MtpPortDescriptor Build()
            {
                var port = new MtpPortDescriptor(Id, Name);
                foreach (var signal in _signals)
                {
                    port.AddSignal(signal);
                }

                return port;
            }
        }
    }
}
