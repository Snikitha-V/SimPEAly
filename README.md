# simPEAly — OPC UA Server Simulator

This is a minimal OPC UA server simulator in .NET 8 that reads a simple AutomationML (AML) file (`Manifest.aml`) and dynamically creates OPC UA variable nodes from it. Clients such as UaExpert or a Process Orchestration Layer (POL) can connect to read, write, and subscribe to the variables.

Files added:
- `simPEAly.csproj` — project file (targets .NET 8)
- `Program.cs` — app entry and lifecycle handling
- `UaServer.cs` — basic OPC UA server scaffold and node manager
- `ManifestParser.cs` — simple AML parser that extracts <Variable .../> entries
- `Manifest.aml` — example AML manifest with sample variables
- `README.md` — this file

Prerequisites
- .NET 8 SDK installed: https://dotnet.microsoft.com/en-us/download/dotnet/8.0
- Optional: UaExpert or other OPC UA client to connect

NuGet packages
The project references `OPCFoundation.NetStandard.Opc.Ua.Server`. If you need a specific version, update `simPEAly.csproj` or run:

```powershell
dotnet add package OPCFoundation.NetStandard.Opc.Ua.Server
```

Build and run
1. Open a terminal in the project folder (e.g., `c:\Users\sniki\OneDrive\Desktop\simPEAly`).
2. Restore and build:

```powershell
dotnet restore
dotnet build
```

3. Run the server:

```powershell
dotnet run --project .
```

By default the code writes a message about the server starting and attempts to load `Manifest.aml` from the current working directory. The example server exposes variables from the AML file.

Connecting with UaExpert
1. Start UaExpert and add a new server connection.
2. Use the discovery URL or direct endpoint URL: `opc.tcp://localhost:4840/simPEAly` (note: the exact endpoint depends on the OPC UA stack's configured endpoint; check server console output for the exact address).
3. Connect (use no security / anonymous if not configuring certificates in this example).
4. Browse the address space under `Objects` → `SimPEAly` (or search for nodes by name) to find variables like `Temperature`, `Pressure`, `FlowRate`, `Running`.

Notes and next steps
- This is a scaffold and demonstration. The OPC UA server package requires proper ApplicationConfiguration and certificates for production use.
- The AML parser is intentionally tiny — it looks for `<Variable/>` elements. For full AutomationML support, consider using a dedicated AML library or expanding the parser.
- Add robust error handling, security (certificates), and support for variable value simulation/updates (timers) as next steps.

If you want, I can:
- Add a background updater to change simulated variable values over time.
- Improve the AML parsing to support nested objects and attribute mapping.
- Add a lightweight unit test to validate parsing and node creation.

If you see "The term 'dotnet' is not recognized..." when running commands
---------------------------------------------------------------------
This means the .NET SDK is not installed or the `dotnet` command is not on your PATH.

Quick fixes (Windows PowerShell):

1) Install .NET 8 SDK

If you have winget:

```powershell
winget install --id Microsoft.DotNet.SDK.8 -e
```

Or download and run the installer from Microsoft:
https://dotnet.microsoft.com/en-us/download/dotnet/8.0

2) Restart PowerShell

After installation close and reopen PowerShell so PATH updates take effect. Then verify:

```powershell
dotnet --info
```

3) If `dotnet` still isn't recognized

- Verify that `C:\Program Files\dotnet\` (or `C:\Program Files (x86)\dotnet\`) exists. If it does, add it to your PATH (User or System env vars) and restart PowerShell.

```powershell
# Add to current session PATH (temporary)
$env:PATH += ";C:\Program Files\dotnet"
dotnet --info
```

If that works, permanently add it through System > Advanced system settings > Environment Variables, or run PowerShell as Administrator and modify the registry/profile.

Alternative: run with Docker (no dotnet SDK required locally)
---------------------------------------------------------
If you prefer not to install the SDK or want a reproducible runtime, you can run the server in Docker. The repository includes a `Dockerfile` and `docker-compose.yml`.

Build and run with Docker (Docker Desktop required):

```powershell
# Build the container image
docker build -t simpealy:latest .

# Run (expose port 4840)
docker run --rm -p 4840:4840 --name simpealy simpealy:latest

# Or use docker-compose
docker-compose up --build
```

When the container is running the server will be reachable at `opc.tcp://<host-ip>:4840/simPEAly` (for local Docker Desktop use `localhost`).

If you encounter any errors while installing .NET or running the Docker image, paste the full terminal output here and I'll fix the instructions or project files.
