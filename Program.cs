using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace SimPEAly
{
    internal static class Program
    {
        private static MyOpcServer? _server;
        private static readonly CancellationTokenSource Cts = new();

        public static async Task Main(string[] args)
        {
            Console.WriteLine("==============================================");
            Console.WriteLine("     SimPEAly MTP OPC UA Server v1.0");
            Console.WriteLine("==============================================\n");

            try
            {
                if (args.Length > 0 && (string.Equals(args[0], "--test-client", StringComparison.OrdinalIgnoreCase) || string.Equals(args[0], "client", StringComparison.OrdinalIgnoreCase)))
                {
                    var endpointUrl = args.Length > 1 ? args[1] : "opc.tcp://localhost:4840/";
                    await RunQuickClientAsync(endpointUrl);
                    return;
                }

                // Step 1: Resolve AML file path
                var amlPath = ResolveAmlPath(args);

                // Step 2: Parse AML file using AmlParser
                List<AmlOpcUaItem> items = File.Exists(amlPath)
                    ? AmlParser.Parse(amlPath)
                    : new List<AmlOpcUaItem>();

                if (items.Count == 0)
                    Console.WriteLine("⚠️  No OPC UA Items found in AML file. Starting with empty address space.\n");
                else
                    Console.WriteLine($"✓ Found {items.Count} OPC UA Items in AML file.\n");

                // Step 3: Initialize OPC UA server
                Console.WriteLine("Step 3: Starting OPC UA Server...\n");
                _server = new MyOpcServer(items);

                // Step 4: Handle Ctrl+C
                Console.CancelKeyPress += (_, e) =>
                {
                    e.Cancel = true; // prevent immediate termination
                    Cts.Cancel();
                };

                // Step 5: Start the OPC UA server and Web host
                _server.Start();

                Console.WriteLine("\n✓ OPC UA server started!");
                Console.WriteLine($"✅ OPC UA Listening on port: {_server.Port}");

                var webHost = SignalRServer.BuildWebHost(args);
                var webCts = new CancellationTokenSource();
                _ = webHost.RunAsync(webCts.Token);
                Console.WriteLine("✅ Web host started on http://localhost:5000 (default) with SignalR and /api/logs");
                Console.WriteLine("\nPress Ctrl+C to stop the server...\n");

                // Step 6: Block until cancellation requested (Ctrl+C)
                try
                {
                    Cts.Token.WaitHandle.WaitOne();
                }
                catch (ObjectDisposedException) { }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("\nShutdown requested...");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Fatal error: {ex}");
            }
            finally
            {
                await ShutdownAsync();
            }
        }

        private static async Task RunQuickClientAsync(string endpointUrl)
        {
            Console.WriteLine($"QuickClient: Connecting to {endpointUrl}");

            var config = new ApplicationConfiguration
            {
                ApplicationName = "SimPEAlyQuickClient",
                ApplicationType = ApplicationType.Client,
                SecurityConfiguration = new SecurityConfiguration
                {
                    AutoAcceptUntrustedCertificates = true,
                    RejectSHA1SignedCertificates = false
                },
                TransportQuotas = new TransportQuotas { OperationTimeout = 10000 },
                ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 60000 },
                CertificateValidator = new CertificateValidator()
            };
            await config.Validate(ApplicationType.Client);
            config.CertificateValidator.Update(config);

            var selected = CoreClientUtils.SelectEndpoint(endpointUrl, false, 5000);
            using var session = await Session.Create(
                config,
                new ConfiguredEndpoint(null, selected, EndpointConfiguration.Create(config)),
                false,
                "SimPEAlyQuickClient",
                60000,
                null,
                null);

            Console.WriteLine("QuickClient: Connected. Browsing Objects...");
            var browser = new Browser(session)
            {
                BrowseDirection = BrowseDirection.Forward,
                ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
                IncludeSubtypes = true,
                NodeClassMask = (int)(NodeClass.Object | NodeClass.Variable)
            };
            var refs = browser.Browse(ObjectIds.ObjectsFolder);
            Console.WriteLine($"QuickClient: Objects has {refs?.Count ?? 0} references.");
            if (refs != null)
            {
                foreach (var r in refs)
                    Console.WriteLine($" - {r.BrowseName}");
            }

            // Try to browse MTPItems
            Console.WriteLine("QuickClient: Attempting to browse 'MTPItems' folder...");
            var nsIndexInt = session.NamespaceUris.GetIndex("http://simpealy.local/UA/MTP/");
            var nsIndex = nsIndexInt >= 0 ? (ushort)nsIndexInt : (ushort)0;
            var mtpNodeId = new NodeId("MTPItems", nsIndex);
            var br = browser.Browse(mtpNodeId);
            int printed = 0;
            if (br != null)
            {
                foreach (var r in br)
                {
                    Console.WriteLine($"   * {r.BrowseName}");
                    printed++;
                    if (printed >= 10) break;
                }
            }

            Console.WriteLine("QuickClient: Done. Closing session.");
            await session.CloseAsync();
        }

        /// <summary>
        /// Resolves AML file path from command-line arguments or searches current directory.
        /// </summary>
        private static string ResolveAmlPath(string[] args)
        {
            string requested = args.Length > 0 ? args[0] : "Manifest.aml";

            if (File.Exists(requested))
            {
                Console.WriteLine($"Using AML file: {requested}");
                return requested;
            }

            var dir = Directory.GetCurrentDirectory();
            var candidates = Directory.GetFiles(dir, "*.aml", SearchOption.TopDirectoryOnly);

            string? amlPath = candidates.FirstOrDefault(f =>
                                  string.Equals(Path.GetFileName(f), requested, StringComparison.OrdinalIgnoreCase))
                              ?? candidates.FirstOrDefault(f => Path.GetFileName(f).Equals("Manifest.aml", StringComparison.OrdinalIgnoreCase))
                              ?? candidates.FirstOrDefault(f => Path.GetFileName(f).Equals("manifest.aml", StringComparison.OrdinalIgnoreCase));

            if (amlPath != null)
            {
                Console.WriteLine($"Using AML file: {amlPath}");
                return amlPath;
            }

            Console.WriteLine($"⚠️ AML file not found: {requested}");
            Console.WriteLine("Usage: dotnet run [AML_FILE_PATH]");
            return requested; // Will start with empty address space
        }

        /// <summary>
        /// Gracefully stops the OPC UA server.
        /// </summary>
        private static async Task ShutdownAsync()
        {
            if (_server != null)
            {
                try
                {
                    await _server.StopAsync();
                    Console.WriteLine("✅ Server shut down complete. Goodbye!");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"⚠️ Error during shutdown: {ex.Message}");
                }
            }
        }
    }
}
