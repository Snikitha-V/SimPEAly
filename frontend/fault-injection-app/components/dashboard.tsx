import type React from "react"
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
  const recentAlerts = alerts.slice(-5).reverse()
  const activeConnections = analytics?.activeConnections ?? systemStatus.connectedClients
  const totalNodesText = analytics
    ? `${formatNumber(analytics.totalNodes)} (${formatNumber(analytics.writableNodes)} writable)`
    : systemStatus.mtpLoaded
      ? "Tracking"
      : "—"

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <h2 className="text-3xl font-bold text-slate-900">System Dashboard</h2>
        <div className="text-sm text-slate-500">Last updated: {systemStatus.lastUpdate.toLocaleTimeString()}</div>
      </div>

      {/* Status Cards */}
      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-6">
        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <div className="flex items-center justify-between">
            <div>
              <p className="text-sm font-medium text-slate-600">OPC UA Server</p>
              <p
                className={`text-2xl font-bold ${
                  systemStatus.opcuaServer === "running"
                    ? "text-green-600"
                    : systemStatus.opcuaServer === "error"
                      ? "text-red-600"
                      : "text-slate-400"
                }`}
              >
                {systemStatus.opcuaServer.toUpperCase()}
              </p>
            </div>
            <div
              className={`p-3 rounded-full ${
                systemStatus.opcuaServer === "running"
                  ? "bg-green-100"
                  : systemStatus.opcuaServer === "error"
                    ? "bg-red-100"
                    : "bg-slate-100"
              }`}
            >
              <Server
                className={`w-6 h-6 ${
                  systemStatus.opcuaServer === "running"
                    ? "text-green-600"
                    : systemStatus.opcuaServer === "error"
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
              <p className={`text-2xl font-bold ${systemStatus.mtpLoaded ? "text-green-600" : "text-slate-400"}`}>
                {systemStatus.mtpLoaded ? "LOADED" : "NOT LOADED"}
              </p>
            </div>
            <div className={`p-3 rounded-full ${systemStatus.mtpLoaded ? "bg-green-100" : "bg-slate-100"}`}>
              <FileText className={`w-6 h-6 ${systemStatus.mtpLoaded ? "text-green-600" : "text-slate-400"}`} />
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
            <StatsRow label="Server Uptime" value={formatDuration(analytics?.uptimeSeconds)} />
            <StatsRow label="Total Connections" value={formatNumber(analytics?.totalConnections)} />
            <StatsRow label="Active Connections" value={formatNumber(activeConnections)} />
            <StatsRow label="Data Points Logged" value={formatNumber(analytics?.totalDataPoints)} />
            <StatsRow label="Manual Writes" value={formatNumber(analytics?.totalWrites)} />
            <StatsRow label="MTP Uploads" value={formatNumber(analytics?.totalUploads)} />
            <StatsRow label="OPC UA Nodes" value={totalNodesText} />
            <StatsRow label="Log Entries" value={formatNumber(analytics?.totalLogEntries)} />
            {analytics ? (
              <>
                <StatsRow label="Last Data Point" value={formatTimestamp(analytics.lastDataPointAt)} />
                <StatsRow label="Last Manual Write" value={formatTimestamp(analytics.lastManualWriteAt)} />
                <StatsRow label="Last MTP Upload" value={formatTimestamp(analytics.lastUploadAt)} />
              </>
            ) : null}
            {analytics?.totalErrors ? (
              <StatsRow label="Errors Recorded" value={formatNumber(analytics.totalErrors)} emphasize />
            ) : null}
          </div>
        </div>
      </div>
    </div>
  )
}

export default Dashboard
