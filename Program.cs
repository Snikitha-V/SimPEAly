using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SimPEAly
{
    // Typed DTO for OPC UA node description (avoids anonymous type inference issues during serialization)
    public sealed record NodeDto(
        string nodeId,
        string identifier,
        string displayName,
        string nodeClass,
        string dataType,
        string value,
        string accessLevel,
        string namespaceUri
    );

internal static class Program
{
    private static readonly CancellationTokenSource Cts = new();

    public static async Task Main(string[] args)
    {
        PrintBanner();

        // Load AML repository (or fallback to empty if corrupt)
        var amlPath = ResolveAmlPath(args);
        AmlRepository repository;
        try
        {
            repository = AmlRepository.Load(amlPath);
            Console.WriteLine($"✅ Loaded {repository.GetItemCount()} AML items (mock mode)");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"⚠️ Failed to load AML file '{amlPath}': {ex.Message}");
            Console.WriteLine("➡️  Falling back to empty repository.");
            repository = AmlRepository.CreateEmpty(amlPath);
        }

        var builder = WebApplication.CreateBuilder(args);
        ConfigureServices(builder.Services, repository);
        var app = builder.Build();
        Configure(app, repository);

    var runTask = app.RunAsync("http://0.0.0.0:5000");
        Console.WriteLine("🌐 Backend (mock mode) listening at http://localhost:5000");
        Console.WriteLine("🟡 OPC UA server disabled for evaluation – serving mock data only.");

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Cts.Cancel(); };
        try { await Task.Delay(Timeout.Infinite, Cts.Token); } catch (OperationCanceledException) { }

        Console.WriteLine("🧹 Shutting down...");
        await app.StopAsync();
        await runTask;
        Console.WriteLine("👋 Done.");
    }

    private static void ConfigureServices(IServiceCollection services, AmlRepository repository)
    {
        services.AddSignalR(o => { o.EnableDetailedErrors = true; });
        services.AddSingleton(repository);
        services.AddSingleton<SqliteLogger>();
        services.AddSingleton<SystemMetrics>();
        services.AddSingleton<MtpState>();
        services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyHeader().AllowAnyMethod().AllowCredentials().SetIsOriginAllowed(_ => true)));
    }

    private static void Configure(WebApplication app, AmlRepository repository)
    {
        app.UseCors();
    app.MapHub<SimulationHub>("/simulationHub");
    // Additional hub path for legacy frontend expectation
    app.MapHub<SimulationHub>("/hubs/simulation");

        // Start lightweight in-process simulation loop to change values periodically
        StartInProcessSimulation(app.Services, repository);

        // Nodes (mock from repository)
        app.MapGet("/api/opcua/nodes", (AmlRepository repo) =>
        {
            var nodes = repo.GetItems().Select(i => new NodeDto(
                nodeId: i.Identifier,
                identifier: i.Identifier,
                displayName: i.Name ?? i.Identifier,
                nodeClass: "Variable",
                dataType: i.DataType ?? "String",
                value: i.Value ?? string.Empty,
                accessLevel: i.HasWriteAccess() ? "ReadWrite" : "Read",
                namespaceUri: i.Namespace ?? string.Empty
            )).ToArray();
            return Results.Json(nodes);
        });

        // AML items raw
        app.MapGet("/api/aml/items", () => Results.Json(repository.GetItems()));
        app.MapGet("/api/aml/items/{identifier}", (string identifier) =>
        {
            return repository.TryGetItem(identifier, out var item) && item != null
                ? Results.Json(item)
                : Results.NotFound();
        });

        // Write (updates repository + logs + SignalR broadcast for performance & logger UI)
        app.MapPut("/api/aml/items/{identifier}", async (string identifier, WriteRequest body, AmlRepository repo, SqliteLogger logger, IHubContext<SimulationHub> hub, SystemMetrics metrics) =>
        {
            if (body == null || body.Value == null) return Results.BadRequest(new { error = "invalid_payload" });
            if (!repo.TryGetItem(identifier, out var current) || current == null) return Results.NotFound();

            if (!repo.TryUpdateValue(identifier, body.Value, out var updated, out var previousValue, out var error))
            {
                return error switch
                {
                    "forbidden" => Results.StatusCode(StatusCodes.Status403Forbidden),
                    _ => Results.BadRequest(new { error })
                };
            }

            if (updated != null)
            {
                var entry = new OpcUaLogEntry
                {
                    Timestamp = DateTime.UtcNow,
                    Identifier = updated.Identifier,
                    Name = string.IsNullOrWhiteSpace(updated.Name) ? updated.Identifier : updated.Name,
                    Namespace = updated.Namespace,
                    DataType = updated.DataType,
                    Value = updated.Value,
                    PreviousValue = previousValue,
                    ChangeType = "write",
                    ClientId = body.ClientId,
                    Quality = "Good"
                };
                logger.LogChange(entry, updated);
                await hub.Clients.All.SendAsync("ReceiveUpdate", entry);
                metrics.TrackManualWrite();
            }

            return Results.Json(updated);
        });

        // Performance metrics derived from current repository snapshot (simple live view)
        app.MapGet("/api/performance", (AmlRepository repo) =>
        {
            var numericTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "double","float","real","decimal","number","int","int32","int64","integer","long","short","byte"
            };
            var items = repo.GetItems();
            var metrics = items.Where(i => !string.IsNullOrWhiteSpace(i.Identifier))
                .Select(i =>
                {
                    var isNumeric = numericTypes.Contains(i.DataType ?? "");
                    double? numericValue = null;
                    if (isNumeric && double.TryParse(i.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
                        numericValue = dv;
                    var unit = InferUnit(i);
                    return new
                    {
                        identifier = i.Identifier,
                        name = string.IsNullOrWhiteSpace(i.Name) ? i.Identifier : i.Name,
                        dataType = i.DataType,
                        @namespace = i.Namespace,
                        performanceTag = i.PerformanceTag,
                        currentValue = i.Value,
                        numericValue,
                        isNumeric,
                        unit,
                        series = numericValue.HasValue ? new[] { new { timestamp = i.Timestamp.ToUniversalTime().ToString("o"), value = numericValue.Value } } : Array.Empty<object>()
                    };
                })
                .ToArray();
            return Results.Json(new { metrics, generatedAt = DateTime.UtcNow.ToString("o") });
        });

        // Analytics
        app.MapGet("/api/system/analytics", (SystemMetrics metrics, MtpState mtp) =>
        {
            // Minimal analytics per latest dashboard requirement: remove node counts, writes, connections, data points.
            var total = repository.GetItemCount(); // still used internally to derive status
            var serverStatus = total > 0 || mtp.MtpLoaded ? "running" : "stopped";
            var snapshot = metrics.BuildSnapshot(total, 0, mtp.MtpLoaded, serverStatus);
            return Results.Json(new
            {
                startedAt = snapshot.StartedAt.ToString("o"),
                uptimeSeconds = snapshot.UptimeSeconds,
                serverStatus = snapshot.ServerStatus,
                mtpLoaded = snapshot.MtpLoaded,
                totalErrors = snapshot.TotalErrors
                // All other counters intentionally omitted
            });
        });

        app.MapGet("/api/ping", () => Results.Json(new { ok = true, time = DateTime.UtcNow }));

        // Logs endpoint (returns empty list in pure mock mode until writes occur)
        app.MapGet("/api/logs", (SqliteLogger logger) => Results.Json(logger.QueryLogs(200)));

        // MTP/AML upload (replaces repository contents) - mock parsing only
        app.MapPost("/api/mtp/upload", async (HttpRequest request, SystemMetrics metrics, MtpState mtp) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "invalid_form" });
            var form = await request.ReadFormAsync();
            var file = form.Files.FirstOrDefault();
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "no_file" });
            var tempPath = Path.GetTempFileName();
            await using (var fs = File.OpenWrite(tempPath))
            {
                await file.CopyToAsync(fs);
            }
            try
            {
                var newItems = repository.ReplaceWithUploaded(tempPath);
                metrics.TrackMtpUpload();
                mtp.SetLoaded(file.FileName);
                return Results.Json(newItems);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ MTP upload failed: {ex.Message}");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
            finally
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
        });

        // MTP status & metadata endpoint (lightweight summary for frontend dashboard)
        app.MapGet("/api/mtp/info", (MtpState mtp) =>
        {
            var items = repository.GetItems();
            var namespaces = items.Select(i => i.Namespace).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
            var dataTypes = items.Select(i => i.DataType).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
            return Results.Json(new
            {
                mtpLoaded = mtp.MtpLoaded,
                fileName = mtp.FileName,
                uploadedAt = mtp.UploadedAt?.ToString("o"),
                nodeCount = items.Count,
                namespaces,
                dataTypes
            });
        });
    } // end Configure

    private static void StartInProcessSimulation(IServiceProvider services, AmlRepository repository)
    {
        // Fire & forget task to mutate values every second with random dynamics
        // Numeric types: uniform random within [Min,Max] (or [0,100] fallback)
        // Boolean types: occasional random toggle
        const int intervalMs = 1000; // adjust if you want faster updates
        _ = Task.Run(async () =>
        {
            var hub = services.GetRequiredService<IHubContext<SimulationHub>>();
            var logger = services.GetRequiredService<SqliteLogger>();
            var metrics = services.GetRequiredService<SystemMetrics>();
            var rand = new Random();
            var lastValues = new Dictionary<string, string>();

            while (!Cts.Token.IsCancellationRequested)
            {
                try
                {
                    var items = repository.GetItems();
                    foreach (var item in items)
                    {
                        if (string.IsNullOrWhiteSpace(item.Identifier)) continue;
                        var dt = (item.DataType ?? "").ToLowerInvariant();
                        if (!(dt.Contains("int") || dt.Contains("double") || dt.Contains("float") || dt.Contains("real") || dt.Contains("bool"))) continue;
                        // If user just wrote a value, give it a short grace period before overriding
                        if ((DateTime.UtcNow - item.Timestamp).TotalSeconds < 2) continue;

                        string newStringValue;
                        if (dt.Contains("bool"))
                        {
                            var prevBool = (lastValues.TryGetValue(item.Identifier, out var prevStr) && bool.TryParse(prevStr, out var pb)) ? pb : (item.Value?.ToString()?.Equals("true", StringComparison.OrdinalIgnoreCase) ?? false);
                            // 10% chance to toggle; otherwise keep
                            var next = rand.NextDouble() < 0.10 ? !prevBool : prevBool;
                            newStringValue = next.ToString();
                        }
                        else
                        {
                            // Pure uniform random each tick for visible change
                            double min = item.MinValue ?? 0.0;
                            double max = item.MaxValue ?? 100.0;
                            if (min > max) (min, max) = (max, min);
                            if (Math.Abs(max - min) < 1e-9) { min = 0; max = 100; }
                            double value;
                            var attempts = 0;
                            var last = lastValues.TryGetValue(item.Identifier, out var prevStr) && double.TryParse(prevStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var prevNum)
                                ? prevNum : double.NaN;
                            do
                            {
                                value = min + rand.NextDouble() * (max - min);
                                attempts++;
                            } while (attempts < 3 && !double.IsNaN(last) && Math.Abs(value - last) < (max - min) * 0.001); // try to avoid identical/super-close values
                            newStringValue = value.ToString("0.###", CultureInfo.InvariantCulture);
                        }

                        if (!repository.TryUpdateValue(item.Identifier, newStringValue, out var updated, out var prevValue, out _))
                            continue;
                        if (updated == null) continue;
                        lastValues[item.Identifier] = newStringValue;

                        var entry = new OpcUaLogEntry
                        {
                            Timestamp = DateTime.UtcNow,
                            Identifier = updated.Identifier,
                            Name = string.IsNullOrWhiteSpace(updated.Name) ? updated.Identifier : updated.Name,
                            Namespace = updated.Namespace,
                            DataType = updated.DataType,
                            Value = updated.Value,
                            PreviousValue = prevValue,
                            ChangeType = "simulation",
                            ClientId = "sim-tick",
                            Quality = "Good"
                        };
                        logger.LogChange(entry, updated);
                        await hub.Clients.All.SendAsync("ReceiveUpdate", entry, Cts.Token);
                        metrics.TrackDataPoint();
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"⚠️ Simulation tick error: {ex.Message}");
                }

                try { await Task.Delay(intervalMs, Cts.Token); } catch (TaskCanceledException) { }
            }
        }, Cts.Token);
    }

    private sealed record WriteRequest(string Value, string? ClientId);

    private static string ResolveAmlPath(string[] args)
    {
        var requested = args.FirstOrDefault() ?? "Manifest.aml";
        if (File.Exists(requested)) return requested;
        var first = Directory.GetFiles(Directory.GetCurrentDirectory(), "*.aml").FirstOrDefault();
        return first ?? requested;
    }

    private static void PrintBanner()
    {
        var line = new string('=', 55);
        Console.WriteLine(line);
        Console.WriteLine("     🚀 SimPEAly (Mock Mode)");
        Console.WriteLine("   Minimal Service Endpoints Active");
        Console.WriteLine(line);
    }

    // Lightweight unit inference util for performance metrics (heuristic)
    private static string? InferUnit(AmlOpcUaItem item)
    {
        var name = (item.PerformanceTag ?? item.Name ?? item.Identifier).ToLowerInvariant();
        if (name.Contains("temp")) return "°C";
        if (name.Contains("press")) return "bar";
        if (name.Contains("flow")) return "L/min";
        if (name.Contains("eff")) return "%";
        return null;
    }
} // end Program class

} // end namespace
