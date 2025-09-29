using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Opc.Ua;
using HttpStatusCodes = Microsoft.AspNetCore.Http.StatusCodes;

namespace SimPEAly
{
    internal static class Program
    {
        private static MyOpcServer? _opcServer;
        private static OpcUaSimulator? _simulator;
        private static SystemMetrics? _metrics;
        private static readonly CancellationTokenSource Cts = new();
        private const int PerformanceSampleLimit = 240;

        private sealed record WriteValueRequest(string Value, string? ClientId);

        private sealed record PerformancePointDto(DateTime Timestamp, double Value);

        private sealed record PerformanceMetricDto(
            string Identifier,
            string Name,
            string DataType,
            string Namespace,
            string AccessMode,
            string CurrentValue,
            double? NumericValue,
            bool IsNumeric,
            string? PerformanceTag,
            string? Description,
            string? Unit,
            IReadOnlyList<PerformancePointDto> Series);

        public static async Task Main(string[] args)
        {
            PrintBanner();

            WebApplication? app = null;
            Task? webTask = null;

            try
            {
                var amlPath = ResolveAmlPath(args);
                AmlRepository repository;
                List<AmlOpcUaItem> amlItems;
                try
                {
                    repository = AmlRepository.Load(amlPath);
                    amlItems = repository.GetItems().ToList();
                    LogAmlLoadResult(amlItems);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"⚠️ Failed to load AML file '{amlPath}': {ex.Message}");
                    Console.WriteLine("➡️  Falling back to empty repository; OPC UA server will start with no nodes.");
                    repository = AmlRepository.CreateEmpty(amlPath);
                    amlItems = repository.GetItems().ToList();
                }

                var builder = WebApplication.CreateBuilder(args);
                ConfigureServices(builder.Services, repository);

                app = builder.Build();
                _metrics = app.Services.GetRequiredService<SystemMetrics>();
                ConfigureMiddleware(app);
                ConfigureEndpoints(app);

                var hubContext = app.Services.GetRequiredService<IHubContext<SimulationHub>>();
                var logger = app.Services.GetRequiredService<SqliteLogger>();

                await StartOpcUaServer(amlItems, hubContext);
                webTask = StartWebServer(app);
                StartSimulator(hubContext, logger, amlItems);

                Console.CancelKeyPress += (_, e) =>
                {
                    e.Cancel = true;
                    Cts.Cancel();
                };

                await Task.Delay(Timeout.Infinite, Cts.Token);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("\n🛑 Shutdown signal received...");
            }
            catch (Exception ex)
            {
                _metrics?.TrackError();
                Console.WriteLine($"❌ Critical error occurred: {ex}");
            }
            finally
            {
                await Cleanup(app, webTask);
            }
        }

        private static void ConfigureServices(IServiceCollection services, AmlRepository repository)
        {
            services.AddSignalR(options =>
            {
                options.EnableDetailedErrors = true;
                options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            });

            services.AddSingleton(repository);
            services.AddSingleton<SqliteLogger>();
            services.AddSingleton<SystemMetrics>();

            services.AddCors(options =>
            {
                options.AddDefaultPolicy(policy =>
                {
                    policy.WithOrigins("http://localhost:3000", "https://localhost:3001")
                          .AllowAnyHeader()
                          .AllowAnyMethod()
                          .AllowCredentials();
                });
            });
        }

        private static void ConfigureMiddleware(WebApplication app)
        {
            app.UseCors();
            app.UseRouting();
        }

        private static void ConfigureEndpoints(WebApplication app)
        {
            app.MapHub<SimulationHub>("/simulationHub");
            // Removed duplicate mapping to avoid double connections

            app.MapPost("/api/mtp/upload", async context =>
            {
                var files = context.Request.Form.Files;
                if (files.Count == 0)
                {
                    context.Response.StatusCode = HttpStatusCodes.Status400BadRequest;
                    await context.Response.WriteAsync("No file uploaded");
                    return;
                }

                var file = files[0];
                await using var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                ms.Position = 0;

                var tempPath = Path.GetTempFileName();
                await File.WriteAllBytesAsync(tempPath, ms.ToArray());

                try
                {
                    var parsed = AmlParser.Parse(tempPath);
                    _metrics?.TrackMtpUpload();
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(parsed));
                }
                catch (Exception ex)
                {
                    _metrics?.TrackError();
                    context.Response.StatusCode = HttpStatusCodes.Status500InternalServerError;
                    await context.Response.WriteAsync($"Failed to parse AML/MTP: {ex.Message}");
                }
                finally
                {
                    File.Delete(tempPath);
                }
            });

            app.MapGet("/api/opcua/nodes", () =>
            {
                var nodes = _opcServer?.GetAddressSpace() ?? new List<object>();
                return Results.Json(nodes);
            });

            app.MapGet("/api/opcua/recent", (SqliteLogger logger) =>
            {
                var recent = logger.QueryRecent(100);
                return Results.Json(recent);
            });

            app.MapGet("/api/logs", (SqliteLogger logger) =>
            {
                var logs = logger.QueryLogs(500);
                return Results.Json(logs);
            });

            app.MapGet("/api/aml/items", (AmlRepository repository) =>
            {
                var items = repository.GetItems();
                var results = new List<object>(items.Count);

                foreach (var item in items)
                {
                    if (item is null || string.IsNullOrWhiteSpace(item.Identifier))
                    {
                        continue;
                    }

                    var identifier = item.Identifier;
                    var name = string.IsNullOrWhiteSpace(item.Name) ? identifier : item.Name;
                    var dataType = item.DataType;
                    var value = item.Value;
                    var timestamp = item.Timestamp == default
                        ? (DateTime?)null
                        : DateTime.SpecifyKind(item.Timestamp, DateTimeKind.Utc);

                    if (_opcServer?.Variables != null && _opcServer.Variables.TryGetValue(identifier, out var variable))
                    {
                        dataType = ResolveDataType(variable.DataType, dataType);
                        value = FormatValueForClient(UnwrapValue(variable.Value));
                        timestamp = variable.Timestamp;
                    }
                    else if (_opcServer?.TryGetMetadata(identifier, out var metadata) == true && metadata != null)
                    {
                        dataType = string.IsNullOrWhiteSpace(metadata.DataType) ? dataType : metadata.DataType;
                        value = string.IsNullOrWhiteSpace(metadata.Value) ? value : metadata.Value;
                    }

                    results.Add(new
                    {
                        identifier,
                        name,
                        namespaceUri = item.Namespace,
                        description = item.Description,
                        value,
                        dataType = dataType ?? "String",
                        access = item.Access,
                        accessLabel = item.GetAccessModeString(),
                        minValue = item.MinValue,
                        maxValue = item.MaxValue,
                        step = item.Step,
                        pattern = item.Pattern,
                        performanceTag = item.PerformanceTag,
                        timestamp = timestamp?.ToUniversalTime().ToString("o")
                    });
                }

                return Results.Json(results);
            });

            app.MapGet("/api/aml/items/{identifier}", ([FromRoute] string identifier, [FromQuery] string? clientId, AmlRepository repository, SqliteLogger logger) =>
            {
                if (!repository.TryGetItem(identifier, out var item) || item == null)
                {
                    return Results.NotFound();
                }

                var entry = BuildLogEntry(item, item.Value, null, "read", clientId);
                logger.LogChange(entry, item);
                _metrics?.TrackLogEntry();

                return Results.Json(item);
            });

            app.MapPut("/api/aml/items/{identifier}", async ([FromRoute] string identifier, [FromBody] WriteValueRequest request, AmlRepository repository, SqliteLogger logger, IHubContext<SimulationHub> hub) =>
            {
                if (request is null || request.Value is null)
                {
                    return Results.BadRequest(new { error = "invalid_payload" });
                }

                if (!repository.TryGetItem(identifier, out var currentItem) || currentItem == null)
                {
                    return Results.NotFound();
                }

                if (!TryCoerceValue(currentItem, request.Value, out var typedValue, out var normalisedValue))
                {
                    return Results.BadRequest(new { error = "invalid_value" });
                }

                if (!repository.TryUpdateValue(identifier, normalisedValue, out var updatedItem, out var previousValue, out var error))
                {
                    _metrics?.TrackError();
                    return error switch
                    {
                        "forbidden" => Results.StatusCode(HttpStatusCodes.Status403Forbidden),
                        "not_found" => Results.NotFound(),
                        _ => Results.BadRequest(new { error })
                    };
                }

                if (updatedItem != null)
                {
                    _opcServer?.TryWriteNodeValue(identifier, typedValue ?? normalisedValue);
                    _opcServer?.RefreshMetadata(updatedItem);

                    var logEntry = BuildLogEntry(updatedItem, updatedItem.Value, previousValue, "write", request.ClientId);
                    logger.LogChange(logEntry, updatedItem);
                    await hub.Clients.All.SendAsync("ReceiveUpdate", logEntry);
                    _metrics?.TrackManualWrite();
                }

                return Results.Json(updatedItem);
            });

            app.MapGet("/api/performance", (SqliteLogger logger, AmlRepository repository) => Results.Json(BuildPerformancePayload(logger, repository)));

            app.MapGet("/api/system/analytics", (AmlRepository repository, SystemMetrics metrics) =>
            {
                var totalNodes = repository.GetItemCount();
                var writableNodes = repository.GetWritableCount();
                var snapshot = metrics.BuildSnapshot(totalNodes, writableNodes, totalNodes > 0, GetServerStatus());
                return Results.Json(snapshot);
            });
        }

        private static async Task StartOpcUaServer(List<AmlOpcUaItem> amlItems, IHubContext<SimulationHub> hubContext)
        {
            _opcServer = new MyOpcServer(amlItems, hubContext);
            await _opcServer.StartAsync();
            Console.WriteLine($"🌐 OPC UA Server successfully started on port {_opcServer.Port}");
        }

        private static Task StartWebServer(WebApplication app)
        {
            Console.WriteLine("🌐 Web Server successfully started at http://localhost:5000");
            return app.RunAsync("http://0.0.0.0:5000");
        }

        private static void StartSimulator(IHubContext<SimulationHub> hubContext, SqliteLogger logger, List<AmlOpcUaItem> amlItems)
        {
            var variables = _opcServer?.Variables;
            if (variables is { Count: > 0 })
            {
                var metadata = amlItems.ToDictionary(item => item.Identifier, item => item, StringComparer.OrdinalIgnoreCase);
                _simulator = new OpcUaSimulator(variables, metadata, hubContext, logger, _metrics, 1000);
                _simulator.Start();
                Console.WriteLine("⚡ Data Simulator successfully started");
            }
            else
            {
                Console.WriteLine("⚠️  Simulator not started: No OPC UA variables available");
            }
        }

        private static async Task Cleanup(WebApplication? app, Task? webTask)
        {
            Console.WriteLine("🧹 Cleaning up resources...");

            if (_simulator != null)
            {
                _simulator.Stop();
                _simulator.Dispose();
                _simulator = null;
            }

            if (_opcServer != null)
            {
                await _opcServer.StopAsync();
                _opcServer = null;
            }

            if (app != null)
            {
                try
                {
                    await app.StopAsync();
                    if (webTask != null)
                    {
                        await webTask;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"⚠️  Error during web application cleanup: {ex.Message}");
                }
            }

            Console.WriteLine("👋 SimPEAly Server shutdown complete. Goodbye!");
        }

        private static OpcUaLogEntry BuildLogEntry(AmlOpcUaItem item, string? value, string? previousValue, string changeType, string? clientId)
        {
            return new OpcUaLogEntry
            {
                Timestamp = DateTime.UtcNow,
                Identifier = item.Identifier,
                Name = item.Name,
                Namespace = item.Namespace,
                DataType = item.DataType,
                Value = value ?? string.Empty,
                PreviousValue = previousValue,
                ChangeType = changeType,
                ClientId = clientId,
                Quality = "Good"
            };
        }

        private static string ResolveDataType(NodeId? nodeId, string? fallback)
        {
            if (nodeId != null)
            {
                try
                {
                    var builtIn = TypeInfo.GetBuiltInType(nodeId);
                    if (builtIn != BuiltInType.Null)
                    {
                        return builtIn.ToString();
                    }
                }
                catch
                {
                    // ignore failures and fall back to provided value
                }

                var identifierText = nodeId.Identifier switch
                {
                    string s when !string.IsNullOrWhiteSpace(s) => s,
                    uint u => u.ToString(CultureInfo.InvariantCulture),
                    int i => i.ToString(CultureInfo.InvariantCulture),
                    _ => null
                };

                if (!string.IsNullOrWhiteSpace(identifierText))
                {
                    return identifierText!;
                }
            }

            return string.IsNullOrWhiteSpace(fallback) ? "String" : fallback!;
        }

        private static object? UnwrapValue(object? value) => value is Variant variant ? variant.Value : value;

        private static string FormatValueForClient(object? value)
        {
            if (value == null)
            {
                return string.Empty;
            }

            if (value is bool boolean)
            {
                return boolean ? "true" : "false";
            }

            if (value is DateTime dateTime)
            {
                return dateTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            }

            if (value is IFormattable formattable)
            {
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            }

            var text = value.ToString();
            if (string.Equals(text, "True", StringComparison.Ordinal) || string.Equals(text, "False", StringComparison.Ordinal))
            {
                return (text ?? string.Empty).ToLowerInvariant();
            }

            return text ?? string.Empty;
        }

        private static bool TryCoerceValue(AmlOpcUaItem item, string requestedValue, out object? typedValue, out string normalisedValue)
        {
            typedValue = requestedValue;
            normalisedValue = requestedValue;

            var culture = CultureInfo.InvariantCulture;
            var dataType = item.DataType?.ToLowerInvariant() ?? "string";

            switch (dataType)
            {
                case "double" or "float" or "real":
                    if (double.TryParse(requestedValue, NumberStyles.Float, culture, out var doubleValue))
                    {
                        typedValue = doubleValue;
                        normalisedValue = doubleValue.ToString("G", culture);
                        return true;
                    }
                    return false;

                case "int" or "int32" or "integer":
                    if (int.TryParse(requestedValue, NumberStyles.Integer, culture, out var intValue))
                    {
                        typedValue = intValue;
                        normalisedValue = intValue.ToString(culture);
                        return true;
                    }
                    return false;

                case "long" or "int64":
                    if (long.TryParse(requestedValue, NumberStyles.Integer, culture, out var longValue))
                    {
                        typedValue = longValue;
                        normalisedValue = longValue.ToString(culture);
                        return true;
                    }
                    return false;

                case "bool" or "boolean":
                    if (bool.TryParse(requestedValue, out var boolValue))
                    {
                        typedValue = boolValue;
                        normalisedValue = boolValue.ToString();
                        return true;
                    }

                    if (requestedValue == "0" || requestedValue == "1")
                    {
                        var coerced = requestedValue == "1";
                        typedValue = coerced;
                        normalisedValue = coerced.ToString();
                        return true;
                    }

                    return false;

                case "datetime":
                    if (DateTime.TryParse(requestedValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dateValue))
                    {
                        dateValue = dateValue.ToUniversalTime();
                        typedValue = dateValue;
                        normalisedValue = dateValue.ToString("o", culture);
                        return true;
                    }
                    return false;

                case "byte":
                    if (byte.TryParse(requestedValue, NumberStyles.Integer, culture, out var byteValue))
                    {
                        typedValue = byteValue;
                        normalisedValue = byteValue.ToString(culture);
                        return true;
                    }
                    return false;

                default:
                    return true;
            }
        }

        private static object BuildPerformancePayload(SqliteLogger logger, AmlRepository repository)
        {
            var entries = logger.QueryLogs(500)
                                 .OrderBy(e => e.Timestamp)
                                 .ToList();

            var seriesByIdentifier = new Dictionary<string, List<PerformancePointDto>>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in entries)
            {
                if (!TryParseNumeric(entry.Value, out var numericValue))
                {
                    continue;
                }

                if (!seriesByIdentifier.TryGetValue(entry.Identifier, out var points))
                {
                    points = new List<PerformancePointDto>();
                    seriesByIdentifier[entry.Identifier] = points;
                }

                points.Add(new PerformancePointDto(entry.Timestamp, numericValue));
                if (points.Count > PerformanceSampleLimit)
                {
                    points.RemoveRange(0, points.Count - PerformanceSampleLimit);
                }
            }

            var items = repository.GetItems()
                                  .OrderBy(item => item.PerformanceTag ?? item.Name ?? item.Identifier, StringComparer.OrdinalIgnoreCase)
                                  .ToList();

            var metrics = new List<PerformanceMetricDto>(items.Count);

            foreach (var item in items)
            {
                var identifier = item.Identifier ?? string.Empty;
                seriesByIdentifier.TryGetValue(identifier, out var points);
                points ??= new List<PerformancePointDto>();

                var currentValue = item.Value ?? string.Empty;
                var hasNumericValue = TryParseNumeric(currentValue, out var numericValue);

                if (!hasNumericValue && points.Count > 0)
                {
                    numericValue = points[^1].Value;
                    hasNumericValue = true;
                }

                var numericDataType = IsNumericType(item.DataType);
                var isNumeric = numericDataType && (hasNumericValue || points.Count > 0);

                var performanceTag = string.IsNullOrWhiteSpace(item.PerformanceTag)
                    ? null
                    : item.PerformanceTag;

                metrics.Add(new PerformanceMetricDto(
                    Identifier: identifier,
                    Name: string.IsNullOrWhiteSpace(item.Name) ? identifier : item.Name,
                    DataType: string.IsNullOrWhiteSpace(item.DataType) ? "String" : item.DataType,
                    Namespace: item.Namespace ?? string.Empty,
                    AccessMode: item.GetAccessModeString(),
                    CurrentValue: currentValue,
                    NumericValue: hasNumericValue ? numericValue : null,
                    IsNumeric: isNumeric,
                    PerformanceTag: performanceTag,
                    Description: item.Description,
                    Unit: null,
                    Series: points.ToArray()
                ));
            }

            var numericMetricCount = metrics.Count(m => m.IsNumeric);
            var totalSamples = metrics.Sum(m => m.Series.Count);

            return new
            {
                metrics,
                generatedAt = DateTime.UtcNow,
                summary = new
                {
                    metricCount = metrics.Count,
                    numericMetricCount,
                    totalSamples
                }
            };
        }

        private static bool IsNumericType(string? dataType)
        {
            if (string.IsNullOrWhiteSpace(dataType))
            {
                return false;
            }

            return dataType.Trim().ToLowerInvariant() switch
            {
                "double" or "float" or "real" or "decimal" or "number" or
                "int" or "int32" or "int64" or "integer" or "long" or "short" or "byte" => true,
                _ => false
            };
        }

        private static bool TryParseNumeric(string? value, out double numericValue)
        {
            return double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out numericValue);
        }

        private static string GetServerStatus()
        {
            if (_opcServer == null)
            {
                return "stopped";
            }

            return Cts.IsCancellationRequested ? "stopped" : "running";
        }

        private static string ResolveAmlPath(string[] args)
        {
            var requested = args.Length > 0 ? args[0] : "Manifest.aml";
            if (File.Exists(requested))
            {
                return requested;
            }

            var candidate = Directory.GetFiles(Directory.GetCurrentDirectory(), "*.aml")
                .FirstOrDefault(path => Path.GetFileName(path).Equals(requested, StringComparison.OrdinalIgnoreCase))
                ?? Directory.GetFiles(Directory.GetCurrentDirectory(), "*.aml")
                    .FirstOrDefault(path => Path.GetFileName(path).Equals("Manifest.aml", StringComparison.OrdinalIgnoreCase));

            if (candidate != null)
            {
                Console.WriteLine($"📄 Using AML file: {candidate}");
                return candidate;
            }

            Console.WriteLine($"⚠️  AML file not found: {requested}");
            return requested;
        }

        private static void LogAmlLoadResult(ICollection<AmlOpcUaItem> items)
        {
            if (items.Count > 0)
            {
                Console.WriteLine($"✅ Successfully loaded {items.Count} OPC UA items from AML configuration.");
            }
            else
            {
                Console.WriteLine("⚠️  No OPC UA items found. Initializing with empty address space.");
            }
        }

        private static void PrintBanner()
        {
            Console.WriteLine(new string('=', 55));
            Console.WriteLine("     🚀 SimPEAly MTP OPC UA Server v2.0");
            Console.WriteLine("   Advanced Industrial Automation Platform");
            Console.WriteLine("     with Real-time Data & SignalR Streaming");
            Console.WriteLine(new string('=', 55));
            Console.WriteLine();
        }
    }
}
