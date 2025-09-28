using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

namespace SimPEAly;

/// <summary>
/// Replacement OPC UA server implementation to bypass phantom MyOpcServer issues.
/// </summary>
public sealed class RealOpcServer : StandardServer
{
    private readonly List<AmlOpcUaItem> _items;
    private readonly IHubContext<SimulationHub> _hub; // reserved for future broadcasts
    private MyNodeManager? _nodeManager;
    private ApplicationInstance? _instance;
    private int _port = 4840;

    public int Port => _port;
    public IReadOnlyDictionary<string, BaseDataVariableState>? Variables => _nodeManager?.Variables;
    public IReadOnlyDictionary<string, AmlOpcUaItem>? Metadata => _nodeManager?.Metadata;

    public RealOpcServer(List<AmlOpcUaItem> items, IHubContext<SimulationHub> hub)
    {
        _items = items;
        _hub = hub;
    }

    public async Task StartAsync()
    {
        EnsureDirs();
        var basePort = 4840;
        if (int.TryParse(Environment.GetEnvironmentVariable("OPCUA_PORT"), out var envPort)) basePort = envPort;
        Exception? last = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            _port = basePort + attempt;
            var cfg = BuildConfig(_port);
            _instance = new ApplicationInstance
            {
                ApplicationName = "SimPEAly OPC UA Server",
                ApplicationType = ApplicationType.Server,
                ApplicationConfiguration = cfg
            };
            try { await _instance.CheckApplicationInstanceCertificate(false, 2048); } catch { }
            try
            {
                await Task.Run(() => _instance.Start(this));
                Console.WriteLine($"✅ RealOpcServer started on {_port}");
                foreach (var a in cfg.ServerConfiguration.BaseAddresses) Console.WriteLine($"🌐 {a}");
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                if (ex.Message.Contains("in use", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine($"Port {_port} busy, retrying"); continue; }
                throw;
            }
        }
        throw new Exception("Failed to start OPC UA server", last);
    }

    public Task StopAsync()
    { try { _instance?.Stop(); } catch { } return Task.CompletedTask; }

    protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
    {
        _nodeManager = new MyNodeManager(server, configuration, _items);
        return new MasterNodeManager(server, configuration, null, new INodeManager[] { _nodeManager });
    }

    private static void EnsureDirs()
    { foreach (var d in new[] { "Certificates", "RejectedCertificates" }) if (!Directory.Exists(d)) Directory.CreateDirectory(d); }

    private static ApplicationConfiguration BuildConfig(int port)
    {
        Directory.CreateDirectory("Logs");
        var addresses = new Opc.Ua.StringCollection { $"opc.tcp://0.0.0.0:{port}/SimPEAly/" };
        try { addresses.Add($"opc.tcp://{Dns.GetHostName()}:{port}/SimPEAly/"); } catch { }
        var cfg = new ApplicationConfiguration
        {
            ApplicationName = "SimPEAly",
            ApplicationType = ApplicationType.Server,
            ApplicationUri = $"urn:{Dns.GetHostName()}:SimPEAly",
            ProductUri = "http://simpealy.local/",
            ServerConfiguration = new ServerConfiguration
            {
                BaseAddresses = addresses,
                SecurityPolicies = new ServerSecurityPolicyCollection { new ServerSecurityPolicy { SecurityMode = MessageSecurityMode.None, SecurityPolicyUri = SecurityPolicies.None } },
                UserTokenPolicies = new UserTokenPolicyCollection { new UserTokenPolicy(UserTokenType.Anonymous) }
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
            TraceConfiguration = new TraceConfiguration { OutputFilePath = "Logs/SimPEAly.log", DeleteOnLoad = true, TraceMasks = Utils.TraceMasks.All }
        };
        cfg.Validate(ApplicationType.Server).GetAwaiter().GetResult();
        return cfg;
    }

    public List<object> GetAddressSpace() => _nodeManager?.GetAddressSpaceJson() ?? new List<object>();
    public bool TryWriteNodeValue(string identifier, object newValue) => _nodeManager?.UpdateNodeValue(identifier, newValue) ?? false;
    public bool TryGetMetadata(string identifier, out AmlOpcUaItem? metadata)
    { if (_nodeManager?.Metadata != null && _nodeManager.Metadata.TryGetValue(identifier, out var m)) { metadata = m; return true; } metadata = null; return false; }
    public void RefreshMetadata(AmlOpcUaItem item) => _nodeManager?.UpdateMetadata(item);
}
