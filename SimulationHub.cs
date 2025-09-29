using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;

namespace SimPEAly
{
    public class SimulationHub : Hub
    {
        private readonly SystemMetrics _metrics;

        public SimulationHub(SystemMetrics metrics)
        {
            _metrics = metrics;
        }

        public override async Task OnConnectedAsync()
        {
            _metrics.TrackClientConnected();
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(System.Exception? exception)
        {
            _metrics.TrackClientDisconnected();
            await base.OnDisconnectedAsync(exception);
        }

        public async Task BroadcastLog(object payload)
        {
            await Clients.All.SendAsync("log", payload);
        }

        public async Task BroadcastTelemetry(object payload)
        {
            await Clients.All.SendAsync("telemetry", payload);
        }
    }
}


