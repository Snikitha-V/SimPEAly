using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;
using System.Net.NetworkInformation;

namespace SimPEAly
{
    public class MyOpcServer : StandardServer
    {
        private readonly List<AmlOpcUaItem> _items;
        private ApplicationInstance? _application;
        private MyNodeManager? _nodeManager;
        private OpcUaSimulator? _simulator;
        private int _port = 4840;

        public int Port => _port;

        public MyOpcServer(List<AmlOpcUaItem> items)
        {
            _items = items ?? throw new ArgumentNullException(nameof(items));
        }

        private void EnsureCertificateDirectories()
        {
            var dirs = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Certificates"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RejectedCertificates")
            };

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }
        }

        public async Task StartAsync()
        {
            EnsureCertificateDirectories();

            int basePort = 4840;  // Default to standard OPC UA port for compatibility
            var portEnv = Environment.GetEnvironmentVariable("OPCUA_PORT");
            if (!string.IsNullOrWhiteSpace(portEnv) && int.TryParse(portEnv, out int envPort))
                basePort = envPort;

            Exception? lastEx = null;

            for (int attempt = 0; attempt < 10; attempt++)
            {
                _port = basePort + attempt;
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
                await Task.Run(() =>
                {
                    try
                    {
                        _application.Start(this);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Detailed startup error: {ex}");
                        throw;
                    }
                });

                if (_nodeManager != null)
                {
                    _simulator = new OpcUaSimulator(_nodeManager.Variables);
                    _simulator.Start();
                }

                Console.WriteLine($"✅ OPC UA Server started on port {_port}");
                Console.WriteLine($"✅ {_items.Count} AML items loaded into address space");                    Console.WriteLine("🌐 OPC UA endpoints (use in UAExpert):");
                    foreach (var addr in config.ServerConfiguration.BaseAddresses)
                        Console.WriteLine($" - {addr}");

                    return;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    if (ex.Message.Contains("in use", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"⚠️ Port {_port} in use, trying next...");
                        continue;
                    }
                    Console.WriteLine($"❌ Failed to start server on port {_port}: {ex.Message}");
                    throw;
                }
            }

            throw new Exception("Failed to start OPC UA server after multiple port attempts.", lastEx);
        }

        public void Start()
        {
            StartAsync().GetAwaiter().GetResult();
        }

        public Task StopAsync()
        {
            try
            {
                _simulator?.Stop();
                _application?.Stop();
                Console.WriteLine("🛑 OPC UA Server stopped successfully.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Error stopping server: {ex.Message}");
            }

            return Task.CompletedTask;
        }

        public new void Stop()
        {
            StopAsync().GetAwaiter().GetResult();
        }

        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        {
            _nodeManager = new MyNodeManager(server, configuration, _items);
            return new MasterNodeManager(server, configuration, null, new INodeManager[] { _nodeManager });
        }

        private static ApplicationConfiguration CreateApplicationConfiguration(int port)
        {
            try { Directory.CreateDirectory("Logs"); } catch { }

            var baseAddresses = new Opc.Ua.StringCollection
            {
                // Keep it simple: localhost only
                $"opc.tcp://localhost:{port}/SimPEAly/",
                $"opc.tcp://localhost:{port}/SimPEAly",
                $"opc.tcp://localhost:{port}/simPEAly/",
                $"opc.tcp://localhost:{port}/simPEAly",
                $"opc.tcp://localhost:{port}/"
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
                        new ServerSecurityPolicy { SecurityMode = MessageSecurityMode.None, SecurityPolicyUri = SecurityPolicies.None }
                    },
                    UserTokenPolicies = new UserTokenPolicyCollection
                    {
                        new UserTokenPolicy(UserTokenType.Anonymous)
                    }
                },
                SecurityConfiguration = new SecurityConfiguration
                {
                    ApplicationCertificate = new CertificateIdentifier { StoreType = "Directory", StorePath = "Certificates" },
                    TrustedPeerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = "Certificates" },
                    RejectedCertificateStore = new CertificateTrustList { StoreType = "Directory", StorePath = "RejectedCertificates" },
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

            config.Validate(ApplicationType.Server).Wait();

            config.CertificateValidator.CertificateValidation += (s, e) =>
            {
                if (config.SecurityConfiguration.AutoAcceptUntrustedCertificates &&
                    e.Error.StatusCode == StatusCodes.BadCertificateUntrusted)
                {
                    e.Accept = true;
                    Console.WriteLine($"Accepted untrusted certificate: {e.Certificate?.Subject}");
                }
            };

            return config;
        }
    }
}
