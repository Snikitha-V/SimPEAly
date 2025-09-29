"use client";

import { HubConnection, HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import { API_BASE } from "./utils";

let connection: HubConnection | null = null;
let connecting: Promise<HubConnection> | null = null;

export function getSimulationHub(): HubConnection {
  if (connection) return connection;
  connection = new HubConnectionBuilder()
    .withUrl(`${API_BASE}/simulationHub`)
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build();
  return connection;
}

export async function ensureSimulationHubStarted(): Promise<HubConnection> {
  const hub = getSimulationHub();
  if (hub.state === "Connected" || hub.state === (hub as any).constructor?.HubConnectionState?.Connected) {
    return hub;
  }
  if (!connecting) {
    connecting = hub.start().then(() => hub).finally(() => {
      connecting = null;
    });
  }
  return connecting;
}

export async function stopSimulationHub(): Promise<void> {
  if (connection) {
    try { await connection.stop(); } catch { /* ignore */ }
  }
}
