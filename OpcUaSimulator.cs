using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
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
    public class OpcUaSimulator : IDisposable
    {
        private readonly IReadOnlyDictionary<string, (BaseDataVariableState Variable, AmlOpcUaItem Meta)> _variablesMeta;
        private readonly IHubContext<SimulationHub> _hub;
    private readonly SqliteLogger _logger;
    private readonly SystemMetrics? _metrics;
    private readonly BlockingCollection<(OpcUaLogEntry Entry, AmlOpcUaItem Meta)> _logQueue;
    private readonly Random _rand = new();
    private readonly Dictionary<string, double> _sinPhase = new();

        private CancellationTokenSource? _cts;
        private Task? _simulationTask;
        private Task? _loggerTask;
        private readonly int _intervalMs;

        public OpcUaSimulator(
            IReadOnlyDictionary<string, BaseDataVariableState> variables,
            IReadOnlyDictionary<string, AmlOpcUaItem> meta,
            IHubContext<SimulationHub> hub,
            SqliteLogger? logger = null,
            SystemMetrics? metrics = null,
            int intervalMs = 1000)
        {
            _hub = hub ?? throw new ArgumentNullException(nameof(hub));
            _logger = logger ?? new SqliteLogger();
            _metrics = metrics;
            _logQueue = new BlockingCollection<(OpcUaLogEntry, AmlOpcUaItem)>(new ConcurrentQueue<(OpcUaLogEntry, AmlOpcUaItem)>());
            _intervalMs = Math.Max(50, intervalMs);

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
        }

        // (Removed legacy overload that accepted an MtpModel to simplify codebase.)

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

        private OpcUaLogEntry? UpdateVariable(string key, BaseDataVariableState variable, AmlOpcUaItem meta)
        {
            if (variable == null) return null;

            var currentRaw = variable.Value is Variant variant ? variant.Value : variable.Value;
            var previousValueString = FormatValue(currentRaw);

            var dataType = (meta.DataType ?? variable.DataType?.Identifier?.ToString() ?? "String").ToLowerInvariant();
            var pattern = (meta.Pattern ?? "random").ToLowerInvariant();

            var min = meta.MinValue ?? InferDefaultMin(dataType);
            var max = meta.MaxValue ?? InferDefaultMax(dataType);
            if (min > max) (min, max) = (max, min);
            var step = Math.Max(meta.Step ?? InferDefaultStep(dataType), 0.0001);

            object? newValue = pattern switch
            {
                "sin" => GenerateSinValue(key, dataType, min, max, step),
                "linear" => GenerateLinearValue(dataType, currentRaw, min, max, step),
                _ => GenerateRandomValue(dataType, currentRaw, min, max, step)
            };

            variable.Value = newValue;
            variable.Timestamp = DateTime.UtcNow;
            variable.StatusCode = Opc.Ua.StatusCodes.Good;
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
