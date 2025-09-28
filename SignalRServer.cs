using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SimPEAly
{
	public static class SignalRServer
	{
		public static IHost BuildHost(string[] args)
		{
			return Host.CreateDefaultBuilder(args)
				.ConfigureWebHostDefaults(webBuilder =>
				{
					webBuilder.UseUrls("http://0.0.0.0:5001");
					webBuilder.ConfigureServices(services =>
					{
						services.AddSignalR();
					});

					webBuilder.Configure(app =>
					{
						var env = app.ApplicationServices.GetRequiredService<IHostEnvironment>();

						if (env.IsDevelopment())
						{
							app.UseDeveloperExceptionPage();
						}

						app.UseRouting();

						app.UseEndpoints(endpoints =>
						{
							endpoints.MapHub<SimulationHub>("/simulationHub");
						});
					});
				})
				.Build();
		}
	}
}
