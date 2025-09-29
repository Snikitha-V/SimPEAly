using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

namespace SimPEAly
{
    public class MyOpcServer : StandardServer
    {
        private readonly List<AmlOpcUaItem> _items;
        private readonly IHubContext<SimulationHub> _hub;
        private MyNodeManager? _nodeManager;
        private ApplicationInstance? _application;
        private int _port = 4840;

        public int Port => _port;
        public IReadOnlyDictionary<string, BaseDataVariableState>? Variables => _nodeManager?.Variables;
        public IReadOnlyDictionary<string, AmlOpcUaItem>? Metadata => _nodeManager?.Metadata;

        public MyOpcServer(List<AmlOpcUaItem> items, IHubContext<SimulationHub> hub)
        {
            _items = items ?? throw new ArgumentNullException(nameof(items));
            _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        }

        private void EnsureCertificateDirectories()
        {
            var dirs = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Certificates"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RejectedCertificates")
            };

            foreach (var dir in dirs)
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
        }

        public async Task StartAsync()
        {
            EnsureCertificateDirectories();

            int basePort = 4840;
            if (int.TryParse(Environment.GetEnvironmentVariable("OPCUA_PORT"), out int envPort))
                basePort = envPort;

            Exception? lastException = null;

            for (int attempt = 0; attempt < 10; attempt++)
            {
                _port = basePort + attempt;

                if (!CanBindToPort(_port, out var portReason))
                {
                    Console.WriteLine($"⚠️ Port {_port} unavailable ({portReason}). Trying next...");
                    continue;
                }

                var config = CreateApplicationConfiguration(_port);

                _application = new ApplicationInstance
                {
                    ApplicationName = "SimPEAly MTP OPC UA Server",
                    ApplicationType = ApplicationType.Server,
                    ApplicationConfiguration = config
                };

                try
                {
                    await _application.CheckApplicationInstanceCertificate(false, 2048);
                }
                catch (Exception certEx)
                {
                    Console.WriteLine($"⚠️ Certificate warning: {certEx.Message}");
                }

                try
                {
                    await Task.Run(() => _application.Start(this));

                    Console.WriteLine($"✅ OPC UA Server started on port {_port}");
                    Console.WriteLine($"✅ {_items.Count} AML items loaded");

                    // List configured endpoints
                    Console.WriteLine("🌐 OPC UA endpoints (configured):");
                    foreach (var address in config.ServerConfiguration.BaseAddresses)
                        Console.WriteLine($" - {address}");

                    // Provide shareable LAN links
                    var lanIps = GetLocalIPv4Addresses();
                    if (lanIps.Count > 0)
                    {
                        Console.WriteLine("🔗 Share these with others on your network:");
                        foreach (var ip in lanIps)
                            Console.WriteLine($" - opc.tcp://{ip}:{_port}/SimPEAly/");
                    }
                    else
                    {
                        // Fallback to hostname if no explicit LAN IPs were detected
                        try
                        {
                            var host = Dns.GetHostName();
                            Console.WriteLine("🔗 Shareable endpoint:");
                            Console.WriteLine($" - opc.tcp://{host}:{_port}/SimPEAly/");
                        }
                        catch { /* ignore */ }
                    }

                    return;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    Console.WriteLine($"❌ OPC UA startup failed on port {_port}: {ex.Message}");
                }
                finally
                {
                    if (_application?.Server != this)
                        _application = null;
                }
            }

            throw new Exception("Failed to start OPC UA server after multiple port attempts.", lastException);
        }

        public async Task StopAsync()
        {
            try
            {
                _application?.Stop();
                Console.WriteLine("🛑 OPC UA Server stopped.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Error stopping server: {ex.Message}");
            }

            await Task.CompletedTask;
        }

        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        {
            _nodeManager = new MyNodeManager(server, configuration, _items);
            return new MasterNodeManager(server, configuration, null, new INodeManager[] { _nodeManager });
        }

        private static ApplicationConfiguration CreateApplicationConfiguration(int port)
        {
            Directory.CreateDirectory("Logs");

            var baseAddresses = new Opc.Ua.StringCollection
            {
                // Force IPv4 loopback to avoid IPv6-only listener issues on some macOS setups.
                $"opc.tcp://127.0.0.1:{port}/SimPEAly/"
            };

            var config = new ApplicationConfiguration
            {
                ApplicationName = "SimPEAly",
                ApplicationType = ApplicationType.Server,
                ApplicationUri = $"urn:{Dns.GetHostName()}:SimPEAly",
                ProductUri = "http://simpealy.local/",
                ServerConfiguration = new ServerConfiguration
                {
                    BaseAddresses = baseAddresses,
                    SecurityPolicies = new ServerSecurityPolicyCollection
                    {
                        new ServerSecurityPolicy
                        {
                            SecurityMode = MessageSecurityMode.None,
                            SecurityPolicyUri = SecurityPolicies.None
                        }
                    },
                    UserTokenPolicies = new UserTokenPolicyCollection
                    {
                        new UserTokenPolicy(UserTokenType.Anonymous)
                    }
                },
                SecurityConfiguration = new SecurityConfiguration
                {
                    ApplicationCertificate = new CertificateIdentifier
                    {
                        StoreType = "Directory",
                        StorePath = "Certificates"
                    },
                    TrustedPeerCertificates = new CertificateTrustList
                    {
                        StoreType = "Directory",
                        StorePath = "Certificates"
                    },
                    RejectedCertificateStore = new CertificateTrustList
                    {
                        StoreType = "Directory",
                        StorePath = "RejectedCertificates"
                    },
                    AutoAcceptUntrustedCertificates = true,
                    AddAppCertToTrustedStore = true
                },
                TransportQuotas = new TransportQuotas { OperationTimeout = 15000 },
                ClientConfiguration = new ClientConfiguration(),
                TraceConfiguration = new TraceConfiguration
                {
                    OutputFilePath = "Logs/SimPEAly.log",
                    DeleteOnLoad = true,
                    TraceMasks = Utils.TraceMasks.All
                }
            };

            config.Validate(ApplicationType.Server).GetAwaiter().GetResult();
            config.TraceConfiguration.ApplySettings();
            return config;
        }

        private static System.Collections.Generic.List<string> GetLocalIPv4Addresses()
        {
            var results = new System.Collections.Generic.List<string>();
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var addr = ip.ToString();
                        // Exclude loopback and link-local
                        if (addr != "127.0.0.1" && !addr.StartsWith("169.254."))
                        {
                            results.Add(addr);
                        }
                    }
                }
            }
            catch
            {
                // ignore network discovery issues
            }

            return results;
        }

        private static bool CanBindToPort(int port, out string reason)
        {
            Socket? listenerV4 = null;
            Socket? listenerV6 = null;

            try
            {
                listenerV4 = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
                listenerV4.Bind(new IPEndPoint(IPAddress.Any, port));
            }
            catch (SocketException ex)
            {
                reason = ex.Message;
                return false;
            }
            finally
            {
                listenerV4?.Close();
            }

            if (Socket.OSSupportsIPv6)
            {
                try
                {
                    listenerV6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
                    listenerV6.DualMode = true;
                    listenerV6.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                }
                catch (SocketException ex)
                {
                    // IPv4 succeeded; IPv6 failed. Warn but allow startup.
                    Console.WriteLine($"⚠️ IPv6 bind on port {port} failed: {ex.Message}. Continuing with IPv4.");
                }
                finally
                {
                    listenerV6?.Close();
                }
            }

            reason = "";
            return true;
        }

        public List<object> GetAddressSpace() => _nodeManager?.GetAddressSpaceJson() ?? new List<object>();

        public bool TryWriteNodeValue(string identifier, object newValue)
        {
            return _nodeManager?.UpdateNodeValue(identifier, newValue) ?? false;
        }

        public bool TryGetMetadata(string identifier, out AmlOpcUaItem? metadata)
        {
            if (_nodeManager?.Metadata != null && _nodeManager.Metadata.TryGetValue(identifier, out var item))
            {
                metadata = item;
                return true;
            }

            metadata = null;
            return false;
        }

        public void RefreshMetadata(AmlOpcUaItem item)
        {
            _nodeManager?.UpdateMetadata(item);
        }
    }
}
