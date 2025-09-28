using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;

namespace SimPEAly
{
    public class SimulationHub : Hub
    {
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


