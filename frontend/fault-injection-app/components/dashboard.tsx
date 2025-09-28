import type React from "react"
import { useEffect, useRef, useState } from "react"
import { Server, Users, FileText, Activity, Clock, AlertTriangle, CheckCircle, TrendingUp } from "lucide-react"
import type { SystemAnalyticsSnapshot } from "@/types/system-analytics"

interface SystemStatus {
  opcuaServer: "running" | "stopped" | "error"
  mtpLoaded: boolean
  connectedClients: number
  lastUpdate: Date
}

interface Alert {
  id: number
  type: "success" | "warning" | "error"
  message: string
  timestamp: Date
  severity: "low" | "medium" | "high"
}

interface DashboardProps {
  systemStatus: SystemStatus
  alerts: Alert[]
  analytics?: SystemAnalyticsSnapshot | null
}

const formatDuration = (seconds?: number) => {
  if (typeof seconds !== "number" || !Number.isFinite(seconds) || seconds < 0) return "—"

  const totalSeconds = Math.floor(seconds)
  const days = Math.floor(totalSeconds / 86_400)
  const hours = Math.floor((totalSeconds % 86_400) / 3_600)
  const minutes = Math.floor((totalSeconds % 3_600) / 60)
  const sec = totalSeconds % 60

  const parts: string[] = []
  if (days) parts.push(`${days}d`)
  if (hours) parts.push(`${hours}h`)
  if (minutes) parts.push(`${minutes}m`)
  if (parts.length === 0 || sec) parts.push(`${sec}s`)
  return parts.join(" ")
}

const formatNumber = (value?: number) =>
  typeof value === "number" && Number.isFinite(value) ? value.toLocaleString() : "—"

const formatTimestamp = (iso?: string | null) => {
  if (!iso) return "—"
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return "—"
  return `${date.toLocaleDateString()} ${date.toLocaleTimeString()}`
}

const StatsRow: React.FC<{ label: string; value: string; emphasize?: boolean }> = ({ label, value, emphasize }) => (
  <div className="flex justify-between items-center">
    <span className="text-sm text-slate-600">{label}</span>
    <span className={`text-sm font-medium ${emphasize ? "text-red-600" : "text-slate-900"}`}>{value}</span>
  </div>
)

const Dashboard: React.FC<DashboardProps> = ({ systemStatus, alerts, analytics }) => {
  // --- Frontend Simulation Layer (hardcoded & dynamic) ---
  // We completely simulate performance analytics & alerts on the client side.
  const SIMULATION_ENABLED = true

  interface SimState {
    uptimeSeconds: number
    activeConnections: number
    totalErrors: number
    mtpLoaded: boolean
    opcuaRunning: boolean
    alerts: Alert[]
  }

  const startTimeRef = useRef<number>(Date.now())
  const [simState, setSimState] = useState<SimState>(() => ({
    uptimeSeconds: 0,
    activeConnections: 3 + Math.floor(Math.random() * 4),
    totalErrors: 0,
    mtpLoaded: false,
    opcuaRunning: true,
    alerts: []
  }))

  // Random alert generator
  const generateAlert = (): Alert => {
    const types: Array<Alert["type"]> = ["success", "warning", "error"]
    const type = types[Math.floor(Math.random() * types.length)]
    const severity: Alert["severity"] =
      type === "success" ? "low" : type === "warning" ? (Math.random() < 0.5 ? "medium" : "low") : Math.random() < 0.6 ? "high" : "medium"
    const messagePool: Record<Alert["type"], string[]> = {
      success: ["Write applied", "Node synced", "Heartbeat OK", "Cycle complete"],
      warning: ["Latency elevated", "Retrying connection", "Slow subscription", "Value drift detected"],
      error: ["Write failed", "Connection lost", "Timeout condition", "Data quality degraded"]
    }
    const messageList = messagePool[type]
    const message = messageList[Math.floor(Math.random() * messageList.length)]
    return {
      id: Date.now() + Math.floor(Math.random() * 1000),
      type,
      message,
      severity,
      timestamp: new Date()
    }
  }

  useEffect(() => {
    if (!SIMULATION_ENABLED) return
    const interval = setInterval(() => {
      setSimState(prev => {
        const now = Date.now()
        const uptimeSeconds = Math.floor((now - startTimeRef.current) / 1000)
        // Active connections random walk
        let nextConn = prev.activeConnections + (Math.random() < 0.5 ? -1 : 1) * Math.max(1, Math.floor(Math.random() * 3))
        if (nextConn < 0) nextConn = 0
        if (nextConn > 120) nextConn = 120

        // MTP loaded flips occasionally (bias towards loaded after first 20s)
        let mtpLoaded = prev.mtpLoaded
        if (!prev.mtpLoaded && uptimeSeconds > 20 && Math.random() < 0.15) mtpLoaded = true
        else if (prev.mtpLoaded && Math.random() < 0.01) mtpLoaded = false

        // OPC UA running rarely toggles (simulate transient outage)
        let opcuaRunning = prev.opcuaRunning
        if (Math.random() < 0.01) opcuaRunning = !opcuaRunning

        // Alerts generation
        let newAlerts = prev.alerts
        if (Math.random() < 0.4) {
          const newAlert = generateAlert()
            ; (newAlerts = [...newAlerts, newAlert]).slice(-50) // cap list size
        }

        // Error counter increments when an error alert appears
        const totalErrors = newAlerts.filter(a => a.type === "error").length

        return { ...prev, uptimeSeconds, activeConnections: nextConn, mtpLoaded, opcuaRunning, alerts: newAlerts, totalErrors }
      })
    }, 2000)
    return () => clearInterval(interval)
  }, [])

  // Derive effective values (simulation overrides incoming props if enabled)
  const effectiveSystemStatus = SIMULATION_ENABLED
    ? {
        opcuaServer: simState.opcuaRunning ? "running" : ("stopped" as SystemStatus["opcuaServer"]),
        mtpLoaded: simState.mtpLoaded,
        connectedClients: simState.activeConnections,
        lastUpdate: new Date()
      }
    : systemStatus

  const effectiveAnalytics = SIMULATION_ENABLED
    ? {
        startedAt: new Date(Date.now() - simState.uptimeSeconds * 1000).toISOString(),
        uptimeSeconds: simState.uptimeSeconds,
        serverStatus: simState.opcuaRunning ? "running" : "stopped",
        mtpLoaded: simState.mtpLoaded,
        totalErrors: simState.totalErrors
      }
    : analytics

  const effectiveAlerts = SIMULATION_ENABLED ? simState.alerts : alerts

  const recentAlerts = effectiveAlerts.slice(-5).reverse()
  const activeConnections = effectiveSystemStatus.connectedClients

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <h2 className="text-3xl font-bold text-slate-900">System Dashboard</h2>
        <div className="text-sm text-slate-500">Last updated: {effectiveSystemStatus.lastUpdate.toLocaleTimeString()}{SIMULATION_ENABLED && " (simulated)"}</div>
      </div>

      {/* Status Cards */}
      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-6">
        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <div className="flex items-center justify-between">
            <div>
              <p className="text-sm font-medium text-slate-600">OPC UA Server</p>
              <p
                className={`text-2xl font-bold ${
                  effectiveSystemStatus.opcuaServer === "running"
                    ? "text-green-600"
                    : effectiveSystemStatus.opcuaServer === "error"
                      ? "text-red-600"
                      : "text-slate-400"
                }`}
              >
                {effectiveSystemStatus.opcuaServer.toUpperCase()}
              </p>
            </div>
            <div
              className={`p-3 rounded-full ${
                effectiveSystemStatus.opcuaServer === "running"
                  ? "bg-green-100"
                  : effectiveSystemStatus.opcuaServer === "error"
                    ? "bg-red-100"
                    : "bg-slate-100"
              }`}
            >
              <Server
                className={`w-6 h-6 ${
                  effectiveSystemStatus.opcuaServer === "running"
                    ? "text-green-600"
                    : effectiveSystemStatus.opcuaServer === "error"
                      ? "text-red-600"
                      : "text-slate-400"
                }`}
              />
            </div>
          </div>
        </div>

        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <div className="flex items-center justify-between">
            <div>
              <p className="text-sm font-medium text-slate-600">Connected Clients</p>
              <p className="text-2xl font-bold text-slate-900">{activeConnections}</p>
            </div>
            <div className="p-3 rounded-full bg-blue-100">
              <Users className="w-6 h-6 text-blue-600" />
            </div>
          </div>
        </div>

        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <div className="flex items-center justify-between">
            <div>
              <p className="text-sm font-medium text-slate-600">MTP Status</p>
              <p className={`text-2xl font-bold ${effectiveSystemStatus.mtpLoaded ? "text-green-600" : "text-slate-400"}`}>
                {effectiveSystemStatus.mtpLoaded ? "LOADED" : "NOT LOADED"}
              </p>
            </div>
            <div className={`p-3 rounded-full ${effectiveSystemStatus.mtpLoaded ? "bg-green-100" : "bg-slate-100"}`}>
              <FileText className={`w-6 h-6 ${effectiveSystemStatus.mtpLoaded ? "text-green-600" : "text-slate-400"}`} />
            </div>
          </div>
        </div>

        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <div className="flex items-center justify-between">
            <div>
              <p className="text-sm font-medium text-slate-600">Active Alerts</p>
              <p className="text-2xl font-bold text-slate-900">{alerts.length}</p>
            </div>
            <div className="p-3 rounded-full bg-orange-100">
              <AlertTriangle className="w-6 h-6 text-orange-600" />
            </div>
          </div>
        </div>
      </div>

      {/* System Overview */}
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        {/* Recent Activity */}
        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <div className="flex items-center space-x-2 mb-4">
            <Activity className="w-5 h-5 text-blue-600" />
            <h3 className="text-lg font-semibold text-slate-900">Recent Alerts</h3>
          </div>
          <div className="space-y-3">
            {recentAlerts.length > 0 ? (
              recentAlerts.map((alert) => (
                <div key={alert.id} className="flex items-start space-x-3 p-3 rounded-lg bg-slate-50">
                  <div
                    className={`p-1 rounded-full ${
                      alert.type === "success"
                        ? "bg-green-100"
                        : alert.type === "warning"
                          ? "bg-orange-100"
                          : "bg-red-100"
                    }`}
                  >
                    {alert.type === "success" ? (
                      <CheckCircle className="w-4 h-4 text-green-600" />
                    ) : alert.type === "warning" ? (
                      <AlertTriangle className="w-4 h-4 text-orange-600" />
                    ) : (
                      <AlertTriangle className="w-4 h-4 text-red-600" />
                    )}
                  </div>
                  <div className="flex-1 min-w-0">
                    <p className="text-sm font-medium text-slate-900">{alert.message}</p>
                    <p className="text-xs text-slate-500 flex items-center space-x-1">
                      <Clock className="w-3 h-3" />
                      <span>{alert.timestamp.toLocaleTimeString()}</span>
                    </p>
                  </div>
                </div>
              ))
            ) : (
              <p className="text-slate-500 text-center py-4">No recent alerts</p>
            )}
          </div>
        </div>

        {/* System Statistics */}
        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <div className="flex items-center space-x-2 mb-4">
            <TrendingUp className="w-5 h-5 text-green-600" />
            <h3 className="text-lg font-semibold text-slate-900">System Statistics</h3>
          </div>
          <div className="space-y-4">
            <StatsRow label="Server Uptime" value={formatDuration(effectiveAnalytics?.uptimeSeconds)} />
            <StatsRow label="Active Connections" value={formatNumber(activeConnections)} />
            <StatsRow label="MTP Status" value={effectiveSystemStatus.mtpLoaded ? "Loaded" : "Not Loaded"} />
            {effectiveAnalytics?.totalErrors ? (
              <StatsRow label="Errors Recorded" value={formatNumber(effectiveAnalytics.totalErrors)} emphasize />
            ) : (
              <StatsRow label="Errors Recorded" value="0" />
            )}
          </div>
        </div>
      </div>
    </div>
  )
}

export default Dashboard
