using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Opc.Ua;

namespace SimPEAly
{
    /// <summary>
    /// OPC UA simulator engine: updates variables, logs to SQLite, and streams updates via SignalR.
    /// AML metadata drives simulation behavior.
    /// </summary>
    public class OpcUaSimulator : IDisposable, IMtpModuleController
    {
        private readonly IReadOnlyDictionary<string, (BaseDataVariableState Variable, AmlOpcUaItem Meta)> _variablesMeta;
        private readonly IHubContext<SimulationHub> _hub;
        private readonly SqliteLogger _logger;
        private readonly SystemMetrics? _metrics;
        private readonly BlockingCollection<(OpcUaLogEntry Entry, AmlOpcUaItem Meta)> _logQueue;
        private readonly Random _rand = new();
        private readonly Dictionary<string, double> _sinPhase = new();
        private readonly Dictionary<string, double> _correlationValues = new(StringComparer.OrdinalIgnoreCase);
        private readonly MtpModel _model;
        private readonly IReadOnlyDictionary<string, MtpSignalDescriptor> _signalsById;
        private readonly HashSet<string> _stateNodeIds;
        private readonly Dictionary<string, MtpModuleState> _moduleStates;
        private readonly ConcurrentDictionary<string, int> _transitionCounters = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _stateLock = new();

        private CancellationTokenSource? _cts;
        private Task? _simulationTask;
        private Task? _loggerTask;
        private readonly int _intervalMs;

        public OpcUaSimulator(
            IReadOnlyDictionary<string, BaseDataVariableState> variables,
            IReadOnlyDictionary<string, AmlOpcUaItem> meta,
            IHubContext<SimulationHub> hub,
            MtpModel model,
            SqliteLogger? logger = null,
            SystemMetrics? metrics = null,
            int intervalMs = 1000)
        {
            _hub = hub ?? throw new ArgumentNullException(nameof(hub));
            _model = model ?? throw new ArgumentNullException(nameof(model));
            _logger = logger ?? new SqliteLogger();
            _metrics = metrics;
            _logQueue = new BlockingCollection<(OpcUaLogEntry, AmlOpcUaItem)>(new ConcurrentQueue<(OpcUaLogEntry, AmlOpcUaItem)>());
            _intervalMs = Math.Max(50, intervalMs);
            _signalsById = _model.SignalsByIdentifier;
            _stateNodeIds = new HashSet<string>(_model.ModulesById.Values.Select(m => m.StateNodeId), StringComparer.OrdinalIgnoreCase);
            _moduleStates = new Dictionary<string, MtpModuleState>(StringComparer.OrdinalIgnoreCase);

            // Link variables with AML metadata
            var combined = new Dictionary<string, (BaseDataVariableState, AmlOpcUaItem)>();
            foreach (var kvp in variables)
            {
                if (meta.TryGetValue(kvp.Key, out var amlItem))
                {
                    combined[kvp.Key] = (kvp.Value, amlItem);
                }
                else
                {
                    var variable = kvp.Value;
                    combined[kvp.Key] = (variable, new AmlOpcUaItem
                    {
                        Identifier = kvp.Key,
                        Name = variable.DisplayName?.Text ?? kvp.Key,
                        Namespace = variable.NodeId?.NamespaceIndex.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        DataType = variable.DataType?.Identifier?.ToString() ?? "String",
                        Access = variable.UserAccessLevel != 0 ? variable.UserAccessLevel : (byte)AccessLevels.CurrentRead
                    });
                }
            }
            _variablesMeta = combined;

            InitializeModuleStates();
        }

        public MtpModel Model => _model;

        public MtpModuleState GetState(string moduleId)
        {
            if (string.IsNullOrWhiteSpace(moduleId))
            {
                return MtpModuleState.Stopped;
            }

            lock (_stateLock)
            {
                if (_moduleStates.TryGetValue(moduleId, out var state))
                {
                    return state;
                }
            }

            return MtpModuleState.Stopped;
        }

        public bool TryExecuteCommand(string moduleId, MtpCommand command, string? clientId, out string? error)
        {
            error = null;

            if (string.IsNullOrWhiteSpace(moduleId))
            {
                error = "module_required";
                return false;
            }

            if (!_model.ModulesById.TryGetValue(moduleId, out var module))
            {
                error = "module_not_found";
                return false;
            }

            MtpModuleState? intermediate;
            MtpModuleState final;
            TimeSpan dwell;
            int ticket;

            lock (_stateLock)
            {
                if (!_moduleStates.TryGetValue(moduleId, out var current))
                {
                    current = module.InitialState;
                    _moduleStates[moduleId] = current;
                }

                if (!TryPlanTransition(current, command, out intermediate, out final, out dwell, out error))
                {
                    return false;
                }

                ticket = _transitionCounters.AddOrUpdate(moduleId, 1, (_, value) => value + 1);

                if (intermediate.HasValue)
                {
                    _moduleStates[moduleId] = intermediate.Value;
                }
                else
                {
                    _moduleStates[moduleId] = final;
                }
            }

            if (intermediate.HasValue)
            {
                ApplyModuleState(moduleId, intermediate.Value, "command", clientId, broadcast: true);
            }

            if (!intermediate.HasValue || final != intermediate.Value)
            {
                if (dwell <= TimeSpan.Zero)
                {
                    lock (_stateLock)
                    {
                        _moduleStates[moduleId] = final;
                    }

                    ApplyModuleState(moduleId, final, "transition", clientId, broadcast: true);
                }
                else
                {
                    ScheduleFinalTransition(moduleId, final, dwell, ticket, clientId);
                }
            }

            return true;
        }

        private void InitializeModuleStates()
        {
            foreach (var module in _model.ModulesById.Values)
            {
                _moduleStates[module.Id] = module.InitialState;
                ApplyModuleState(module.Id, module.InitialState, "initial", null, broadcast: false);
            }
        }

        public void Start()
        {
            if (_simulationTask != null) return;

            _cts = new CancellationTokenSource();
            _loggerTask = Task.Run(() => LoggerLoop(_cts.Token));
            _simulationTask = Task.Run(() => SimulationLoop(_cts.Token));

            Console.WriteLine("▶️ Simulation engine started");
        }

        public void Stop()
        {
            if (_cts == null) return;

            try
            {
                _cts.Cancel();
                Task.WaitAll(new[] { _simulationTask!, _loggerTask! }, TimeSpan.FromSeconds(5));
            }
            catch { }
            finally
            {
                _simulationTask = null;
                _loggerTask = null;
                _cts.Dispose();
                _cts = null;
            }

            Console.WriteLine("✅ Simulation engine stopped");
        }

        private async Task SimulationLoop(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    foreach (var kvp in _variablesMeta)
                    {
                        try
                        {
                            var meta = kvp.Value.Meta;
                            var logEntry = UpdateVariable(kvp.Key, kvp.Value.Variable, meta);
                            if (logEntry == null) continue;

                            if (!_logQueue.IsAddingCompleted)
                                _logQueue.Add((logEntry, meta), token);

                            await _hub.Clients.All.SendAsync("ReceiveUpdate", logEntry, token);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"⚠️ Error updating '{kvp.Key}': {ex.Message}");
                            _metrics?.TrackError();
                        }
                    }

                    await Task.Delay(_intervalMs, token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Simulation loop error: {ex}");
                _metrics?.TrackError();
            }
            finally
            {
                _logQueue.CompleteAdding();
                Console.WriteLine("⏹ Simulation loop stopped");
            }
        }

        private void LoggerLoop(CancellationToken token)
        {
            try
            {
                foreach (var item in _logQueue.GetConsumingEnumerable(token))
                {
                    try
                    {
                        _logger.LogChange(item.Entry, item.Meta);
                        _metrics?.TrackDataPoint();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"⚠️ Logger error: {ex.Message}");
                        _metrics?.TrackError();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Logger loop error: {ex}");
                _metrics?.TrackError();
            }
        }

        private bool TryPlanTransition(
            MtpModuleState current,
            MtpCommand command,
            out MtpModuleState? intermediate,
            out MtpModuleState final,
            out TimeSpan dwell,
            out string? error)
        {
            intermediate = null;
            final = current;
            dwell = TimeSpan.Zero;
            error = null;

            switch (command)
            {
                case MtpCommand.Start:
                    if (current is MtpModuleState.Stopped or MtpModuleState.Idle or MtpModuleState.Completed)
                    {
                        intermediate = MtpModuleState.Starting;
                        final = MtpModuleState.Running;
                        dwell = TimeSpan.FromSeconds(3);
                        return true;
                    }
                    error = "module_not_ready";
                    return false;

                case MtpCommand.Hold:
                    if (current is MtpModuleState.Running or MtpModuleState.Starting or MtpModuleState.Restarting)
                    {
                        intermediate = MtpModuleState.Holding;
                        final = MtpModuleState.Held;
                        dwell = TimeSpan.FromSeconds(2);
                        return true;
                    }
                    error = current == MtpModuleState.Held ? "already_held" : "cannot_hold";
                    return false;

                case MtpCommand.Resume:
                    if (current is MtpModuleState.Held or MtpModuleState.Holding)
                    {
                        intermediate = MtpModuleState.Restarting;
                        final = MtpModuleState.Running;
                        dwell = TimeSpan.FromSeconds(2);
                        return true;
                    }
                    error = "cannot_resume";
                    return false;

                case MtpCommand.Stop:
                    if (current is MtpModuleState.Stopped or MtpModuleState.Idle)
                    {
                        error = "already_stopped";
                        return false;
                    }

                    if (current is MtpModuleState.Running or MtpModuleState.Held or MtpModuleState.Holding or MtpModuleState.Restarting or MtpModuleState.Starting or MtpModuleState.Completing)
                    {
                        intermediate = MtpModuleState.Stopping;
                        final = MtpModuleState.Stopped;
                        dwell = TimeSpan.FromSeconds(3);
                        return true;
                    }

                    error = "cannot_stop";
                    return false;

                case MtpCommand.Complete:
                    if (current == MtpModuleState.Completed)
                    {
                        error = "already_completed";
                        return false;
                    }

                    if (current == MtpModuleState.Running)
                    {
                        intermediate = MtpModuleState.Completing;
                        final = MtpModuleState.Completed;
                        dwell = TimeSpan.FromSeconds(4);
                        return true;
                    }

                    error = "cannot_complete";
                    return false;

                case MtpCommand.Abort:
                    if (current == MtpModuleState.Aborted)
                    {
                        error = "already_aborted";
                        return false;
                    }

                    if (current != MtpModuleState.Stopped)
                    {
                        intermediate = MtpModuleState.Aborting;
                        final = MtpModuleState.Aborted;
                        dwell = TimeSpan.FromSeconds(2);
                        return true;
                    }

                    error = "cannot_abort";
                    return false;

                case MtpCommand.Reset:
                    if (current == MtpModuleState.Stopped)
                    {
                        error = "already_reset";
                        return false;
                    }

                    if (current is MtpModuleState.Aborted or MtpModuleState.Completed)
                    {
                        intermediate = MtpModuleState.Clearing;
                        final = MtpModuleState.Stopped;
                        dwell = TimeSpan.FromSeconds(3);
                        return true;
                    }

                    error = "cannot_reset";
                    return false;
            }

            error = "unsupported_command";
            return false;
        }

        private void ScheduleFinalTransition(string moduleId, MtpModuleState finalState, TimeSpan delay, int ticket, string? clientId)
        {
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay);

                    if (!_transitionCounters.TryGetValue(moduleId, out var currentTicket) || currentTicket != ticket)
                    {
                        return;
                    }

                    lock (_stateLock)
                    {
                        _moduleStates[moduleId] = finalState;
                    }

                    ApplyModuleState(moduleId, finalState, "transition", clientId, broadcast: true);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"⚠️ State transition error for module '{moduleId}': {ex.Message}");
                }
            });
        }

        private void ApplyModuleState(string moduleId, MtpModuleState state, string changeType, string? clientId, bool broadcast)
        {
            if (!_model.ModulesById.TryGetValue(moduleId, out var module))
            {
                return;
            }

            var stateNodeId = module.StateNodeId;
            if (!_variablesMeta.TryGetValue(stateNodeId, out var tuple))
            {
                return;
            }

            var variable = tuple.Variable;
            var meta = tuple.Meta;

            var previousValue = meta.Value;
            var stateText = state.ToDisplayName();

            variable.Value = stateText;
            variable.Timestamp = DateTime.UtcNow;
            variable.StatusCode = StatusCodes.Good;
            variable.ClearChangeMasks(null, false);

            meta.Value = stateText;
            meta.Timestamp = variable.Timestamp;

            if (!broadcast)
            {
                return;
            }

            var logEntry = new OpcUaLogEntry
            {
                Timestamp = variable.Timestamp.ToUniversalTime(),
                Identifier = stateNodeId,
                Name = meta.Name,
                Namespace = meta.Namespace,
                DataType = meta.DataType ?? "String",
                Value = stateText,
                PreviousValue = previousValue,
                ChangeType = changeType,
                ClientId = clientId,
                Quality = "Good"
            };

            if (!_logQueue.IsAddingCompleted)
            {
                try
                {
                    _logQueue.Add((logEntry, meta));
                }
                catch (InvalidOperationException) { }
            }

            _ = _hub.Clients.All.SendAsync("ReceiveUpdate", logEntry);
        }

        private object? GenerateModuleSignalValue(
            MtpSignalDescriptor descriptor,
            string dataType,
            string pattern,
            object? current,
            double min,
            double max,
            double step,
            MtpModuleState state)
        {
            var initialValue = GetInitialSignalValue(descriptor, dataType);
            var currentValue = current ?? initialValue;

            var isActiveState = state is MtpModuleState.Running or MtpModuleState.Starting or MtpModuleState.Restarting or MtpModuleState.Completing;
            var patternToUse = string.IsNullOrWhiteSpace(pattern) ? "sin" : pattern;

            if (dataType.Contains("bool"))
            {
                if (state is MtpModuleState.Starting or MtpModuleState.Restarting)
                {
                    return true;
                }

                if (state == MtpModuleState.Completing)
                {
                    return currentValue ?? false;
                }

                var baseline = currentValue is bool b ? b : seedBoolFromInitial(initialValue);
                return _rand.NextDouble() < (isActiveState ? 0.2 : 0.05) ? !baseline : baseline;
            }

            var generated = GenerateCorrelatedValue(descriptor, dataType, patternToUse, min, max, step);

            if (state == MtpModuleState.Completing)
            {
                return ConvertToType(Math.Min(max, max * 0.95), dataType);
            }

            if (!isActiveState)
            {
                return currentValue ?? initialValue ?? generated;
            }

            return generated;

            bool seedBoolFromInitial(object? initial)
            {
                return initial switch
                {
                    bool b => b,
                    string s when bool.TryParse(s, out var parsed) => parsed,
                    _ => (HashCode.Combine(descriptor.Item.Identifier, descriptor.ModuleId) & 1) == 0
                };
            }
        }

        private object? GetInitialSignalValue(MtpSignalDescriptor descriptor, string dataType)
        {
            var raw = descriptor.Item.Value ?? string.Empty;
            var parsed = AmlParser.ParseValue(raw, dataType);
            return parsed ?? raw;
        }

        private object? GenerateUncorrelatedValue(string key, object? current, string dataType, string pattern, double min, double max, double step)
        {
            return pattern switch
            {
                "sin" => GenerateSinValue(key, dataType, min, max, step),
                "linear" => GenerateLinearValue(dataType, current, min, max, step),
                _ => GenerateRandomValue(dataType, current, min, max, step)
            };
        }

        private object GenerateCorrelatedValue(
            MtpSignalDescriptor descriptor,
            string dataType,
            string pattern,
            double min,
            double max,
            double step)
        {
            var groupKey = string.IsNullOrWhiteSpace(descriptor.CorrelationGroup)
                ? descriptor.ModuleId
                : descriptor.CorrelationGroup;

            var baseline = GenerateCorrelationBaseline(groupKey, pattern, min, max, step);
            var correlated = baseline * (descriptor.CorrelationFactor <= 0 ? 1.0 : descriptor.CorrelationFactor);

            if (dataType.Contains("bool"))
            {
                var threshold = min + (max - min) / 2.0;
                return correlated >= threshold;
            }

            var clamped = Clamp(correlated, min, max);
            return ConvertToType(clamped, dataType);
        }

        private double GenerateCorrelationBaseline(string groupKey, string pattern, double min, double max, double step)
        {
            return pattern switch
            {
                "linear" => GenerateCorrelationLinear(groupKey, min, max, step),
                "sin" => GenerateCorrelationSin(groupKey, min, max, step),
                _ => GenerateCorrelationRandom(groupKey, min, max)
            };
        }

        private double GenerateCorrelationSin(string groupKey, double min, double max, double step)
        {
            var key = $"corr:sin:{groupKey}";
            if (!_sinPhase.TryGetValue(key, out var phase))
            {
                phase = 0;
            }

            phase += step;
            _sinPhase[key] = phase;

            var amplitude = (max - min) / 2;
            var midpoint = min + amplitude;
            return midpoint + amplitude * Math.Sin(phase / 12);
        }

        private double GenerateCorrelationLinear(string groupKey, double min, double max, double step)
        {
            var key = $"corr:lin:{groupKey}";
            if (!_correlationValues.TryGetValue(key, out var value))
            {
                value = min;
            }

            value += step;
            if (value > max)
            {
                value = min;
            }

            _correlationValues[key] = value;
            return value;
        }

        private double GenerateCorrelationRandom(string groupKey, double min, double max)
        {
            var key = $"corr:rand:{groupKey}";
            if (!_correlationValues.TryGetValue(key, out var value))
            {
                value = min + _rand.NextDouble() * (max - min);
            }
            else
            {
                var delta = (_rand.NextDouble() - 0.5) * (max - min) * 0.05;
                value = Clamp(value + delta, min, max);
            }

            _correlationValues[key] = value;
            return value;
        }

        private OpcUaLogEntry? UpdateVariable(string key, BaseDataVariableState variable, AmlOpcUaItem meta)
        {
            if (variable == null) return null;

            if (_stateNodeIds.Contains(key))
            {
                // Module state nodes are managed by the controller.
                return null;
            }

            var currentRaw = variable.Value is Variant variant ? variant.Value : variable.Value;
            var previousValueString = FormatValue(currentRaw);

            var dataType = (meta.DataType ?? variable.DataType?.Identifier?.ToString() ?? "String").ToLowerInvariant();
            var pattern = string.IsNullOrWhiteSpace(meta.Pattern)
                ? "sin"
                : meta.Pattern.ToLowerInvariant();

            var min = meta.MinValue ?? InferDefaultMin(dataType);
            var max = meta.MaxValue ?? InferDefaultMax(dataType);
            if (min > max) (min, max) = (max, min);
            var step = Math.Max(meta.Step ?? InferDefaultStep(dataType), 0.0001);

            object? newValue;
            if (_signalsById.TryGetValue(key, out var descriptor))
            {
                var moduleState = GetState(descriptor.ModuleId);
                newValue = GenerateModuleSignalValue(descriptor, dataType, pattern, currentRaw, min, max, step, moduleState);
            }
            else
            {
                newValue = GenerateUncorrelatedValue(key, currentRaw, dataType, pattern, min, max, step);
            }

            variable.Value = newValue;
            variable.Timestamp = DateTime.UtcNow;
            variable.StatusCode = StatusCodes.Good;
            variable.ClearChangeMasks(null, false);

            var newValueString = FormatValue(newValue);
            meta.Value = newValueString;
            meta.Timestamp = variable.Timestamp;

            return new OpcUaLogEntry
            {
                Timestamp = variable.Timestamp.ToUniversalTime(),
                Identifier = key,
                Name = meta.Name,
                Namespace = meta.Namespace,
                DataType = meta.DataType ?? variable.DataType?.Identifier?.ToString() ?? "String",
                Value = newValueString,
                PreviousValue = previousValueString,
                ChangeType = "subscription",
                Quality = "Good"
            };
        }

        private object GenerateSinValue(string cacheKey, string dataType, double min, double max, double step)
        {
            if (!_sinPhase.ContainsKey(cacheKey))
            {
                _sinPhase[cacheKey] = 0;
            }

            _sinPhase[cacheKey] += step;
            var amplitude = (max - min) / 2;
            var midpoint = min + amplitude;
            var raw = midpoint + amplitude * Math.Sin(_sinPhase[cacheKey] / 10);
            return ConvertToType(raw, dataType);
        }

        private object GenerateLinearValue(string dataType, object? current, double min, double max, double step)
        {
            var numeric = ConvertToDouble(current, min);
            numeric += step;
            if (numeric > max) numeric = min;
            return ConvertToType(numeric, dataType);
        }

        private object GenerateRandomValue(string dataType, object? current, double min, double max, double step)
        {
            return dataType switch
            {
                var t when t.Contains("double") || t.Contains("float") || t.Contains("real")
                    => Clamp(ConvertToDouble(current, (min + max) / 2) + (_rand.NextDouble() - 0.5) * step, min, max),
                var t when t.Contains("int") || t.Contains("i32") || t.Contains("i16") || t.Contains("i64")
                    => (int)Clamp(Math.Round(ConvertToDouble(current, min) + _rand.NextDouble() * step * (_rand.Next(0, 2) == 0 ? -1 : 1)), min, max),
                var t when t.Contains("bool")
                    => !(current is bool b) ? _rand.NextDouble() < 0.5 : (_rand.NextDouble() < 0.1 ? !b : b),
                _ => current ?? string.Empty
            };
        }

        private static double ConvertToDouble(object? value, double fallback)
        {
            if (value == null) return fallback;

            return value switch
            {
                double d => d,
                float f => f,
                int i => i,
                long l => l,
                decimal m => (double)m,
                string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => fallback
            };
        }

        private static object ConvertToType(double value, string dataType)
        {
            if (dataType.Contains("int") || dataType.Contains("i32") || dataType.Contains("i16") || dataType.Contains("i64"))
                return (int)Math.Round(value);

            if (dataType.Contains("float"))
                return (float)value;

            return value;
        }

        private static double InferDefaultMin(string dataType) => dataType.Contains("bool") ? 0 : 0;

        private static double InferDefaultMax(string dataType) => dataType.Contains("bool") ? 1 : 100;

        private static double InferDefaultStep(string dataType)
        {
            if (dataType.Contains("int") || dataType.Contains("bool")) return 1;
            if (dataType.Contains("float") || dataType.Contains("double") || dataType.Contains("real")) return 0.5;
            return 1;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }


        private static string FormatValue(object? value)
        {
            return value switch
            {
                null => string.Empty,
                DateTime dt => dt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                bool b => b.ToString(),
                double d => d.ToString("G", CultureInfo.InvariantCulture),
                float f => f.ToString("G", CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty
            };
        }

        public void Dispose() => Stop();
    }
}
