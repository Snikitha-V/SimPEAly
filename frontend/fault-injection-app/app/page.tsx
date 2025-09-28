"use client"

import { useCallback, useEffect, useState } from "react"
import {
  Server,
  Upload,
  Activity,
  AlertTriangle,
  CheckCircle,
  XCircle,
  TrendingUp,
  Database,
  Play,
  Pause,
  RefreshCw,
  PenSquare,
} from "lucide-react"

import Dashboard from "@/components/dashboard"
import MTPManager from "@/components/mtp-manager"
import OPCUANodes from "@/components/opcuanodes"
import PerformanceCharts from "@/components/performance-charts"
import DataLogger from "@/components/data-logger"
import FaultInjection from "@/components/fault-injection"
import AlertPanel from "@/components/alert-panel"
import NodeEditor from "@/components/node-editor"
import { API_BASE } from "@/lib/utils"
import type { SystemAnalyticsSnapshot } from "@/types/system-analytics"

type TabType = "dashboard" | "mtp" | "nodes" | "editor" | "charts" | "logs" | "faults"

interface SystemStatus {
  opcuaServer: "running" | "stopped" | "error"
  mtpLoaded: boolean
  connectedClients: number
  lastUpdate: Date
}

type SystemAnalytics = SystemAnalyticsSnapshot

const toNumber = (value: unknown, fallback = 0): number => {
  const num = Number(value)
  return Number.isFinite(num) ? num : fallback
}

const toOptionalString = (value: unknown): string | null => {
  if (value === null || value === undefined) return null
  const text = String(value)
  return text.length > 0 ? text : null
}

const normaliseAnalytics = (raw: any): SystemAnalytics => ({
  startedAt: toOptionalString(raw?.startedAt ?? raw?.StartedAt),
  uptimeSeconds: toNumber(raw?.uptimeSeconds ?? raw?.UptimeSeconds),
  serverStatus: toOptionalString(raw?.serverStatus ?? raw?.ServerStatus) ?? "stopped",
  mtpLoaded: typeof raw?.mtpLoaded === "boolean" ? raw.mtpLoaded : Boolean(raw?.MtpLoaded),
  totalErrors: toNumber(raw?.totalErrors ?? raw?.TotalErrors),
  // Optional legacy counters (may be undefined if backend trimmed them)
  activeConnections: raw?.activeConnections != null ? toNumber(raw.activeConnections) : undefined,
  totalConnections: raw?.totalConnections != null ? toNumber(raw.totalConnections) : undefined,
  totalDataPoints: raw?.totalDataPoints != null ? toNumber(raw.totalDataPoints) : undefined,
  totalWrites: raw?.totalWrites != null ? toNumber(raw.totalWrites) : undefined,
  totalUploads: raw?.totalUploads != null ? toNumber(raw.totalUploads) : undefined,
  totalLogEntries: raw?.totalLogEntries != null ? toNumber(raw.totalLogEntries) : undefined,
  lastDataPointAt: toOptionalString(raw?.lastDataPointAt ?? raw?.LastDataPointAt),
  lastManualWriteAt: toOptionalString(raw?.lastManualWriteAt ?? raw?.LastManualWriteAt),
  lastUploadAt: toOptionalString(raw?.lastUploadAt ?? raw?.LastUploadAt),
  totalNodes: raw?.totalNodes != null ? toNumber(raw.totalNodes) : undefined,
  writableNodes: raw?.writableNodes != null ? toNumber(raw.writableNodes) : undefined,
})

export default function Page() {
  const [activeTab, setActiveTab] = useState<TabType>("dashboard")
  const [systemStatus, setSystemStatus] = useState<SystemStatus>({
    opcuaServer: "stopped",
    mtpLoaded: false,
    connectedClients: 0,
    lastUpdate: new Date(),
  })
  const [analytics, setAnalytics] = useState<SystemAnalytics | null>(null)


  type AlertType = "success" | "warning" | "error"
  type SeverityType = "low" | "medium" | "high"
  interface Alert {
    id: number
    type: AlertType
    message: string
    timestamp: Date
    severity: SeverityType
  }

  const [alerts, setAlerts] = useState<Alert[]>([
    {
      id: 1,
      type: "warning",
      message: "OPC UA Server not running",
      timestamp: new Date(),
      severity: "medium",
    },
  ])

  const mapServerStatus = useCallback((status: string | undefined): SystemStatus["opcuaServer"] => {
    const normalised = (status ?? "").toLowerCase()
    if (normalised === "running") return "running"
    if (normalised === "error") return "error"
    return "stopped"
  }, [])

  const fetchAnalytics = useCallback(async () => {
    try {
      const res = await fetch(`${API_BASE}/api/system/analytics`)
      if (!res.ok) {
        throw new Error(`Failed to load system analytics (${res.status})`)
      }

      const snapshot = normaliseAnalytics(await res.json())
      const status = mapServerStatus(snapshot.serverStatus)
  const rawConnections = snapshot.activeConnections ?? 0
  const effectiveConnections = status === "running" ? Math.max(rawConnections, 1) : rawConnections

      setAnalytics(snapshot)

      setSystemStatus((prev) => ({
        ...prev,
        lastUpdate: new Date(),
        opcuaServer: status,
  connectedClients: effectiveConnections,
        mtpLoaded: snapshot.mtpLoaded,
      }))

      if (status === "running") {
        setAlerts((prev) => prev.filter((alert) => alert.message !== "OPC UA Server not running"))
      } else {
        setAlerts((prev) => {
          const hasWarning = prev.some((alert) => alert.message === "OPC UA Server not running")
          if (hasWarning) return prev
          return [
            ...prev,
            {
              id: Date.now(),
              type: "warning" as const,
              message: "OPC UA Server not running",
              timestamp: new Date(),
              severity: "medium" as const,
            },
          ]
        })
      }
    } catch (error) {
      console.error("Failed to fetch system analytics", error)
      setSystemStatus((prev) => ({
        ...prev,
        lastUpdate: new Date(),
        opcuaServer: prev.opcuaServer === "error" ? prev.opcuaServer : "error",
        connectedClients: 0,
      }))
      setAlerts((prev) => {
        const hasWarning = prev.some((alert) => alert.message === "OPC UA Server not running")
        if (hasWarning) return prev
        return [
          ...prev,
          {
            id: Date.now(),
            type: "warning" as const,
            message: "OPC UA Server not running",
            timestamp: new Date(),
            severity: "medium" as const,
          },
        ]
      })
    }
  }, [mapServerStatus])

  useEffect(() => {
    fetchAnalytics()
    const interval = setInterval(fetchAnalytics, 5000)
    return () => clearInterval(interval)
  }, [fetchAnalytics])

  const startServer = () => {
    setSystemStatus((prev) => ({ ...prev, opcuaServer: "running", connectedClients: Math.max(prev.connectedClients, 1) }))
    setAlerts((prev) => prev.filter((a) => a.message !== "OPC UA Server not running"))
    setAlerts((prev) => [
      ...prev,
      {
        id: Date.now(),
        type: "success" as const,
        message: "OPC UA Server started successfully",
        timestamp: new Date(),
        severity: "low" as const,
      },
    ])
  }

  const stopServer = () => {
    setSystemStatus((prev) => ({
      ...prev,
      opcuaServer: "stopped",
      connectedClients: 0,
    }))
    setAlerts((prev) => {
      const hasWarning = prev.some((alert) => alert.message === "OPC UA Server not running")
      if (hasWarning) return prev
      return [
        ...prev,
        {
          id: Date.now(),
          type: "warning" as const,
          message: "OPC UA Server not running",
          timestamp: new Date(),
          severity: "medium" as const,
        },
      ]
    })
    setAlerts((prev) => [
      ...prev,
      {
        id: Date.now(),
        type: "warning" as const,
        message: "OPC UA Server stopped",
        timestamp: new Date(),
        severity: "medium" as const,
      },
    ])
  }

  const tabs = [
    { id: "dashboard", label: "Dashboard", icon: Activity },
    { id: "mtp", label: "MTP Manager", icon: Upload },
    { id: "nodes", label: "OPC UA Nodes", icon: Server },
    { id: "editor", label: "Node Editor", icon: PenSquare },
    { id: "charts", label: "Performance", icon: TrendingUp },
    { id: "logs", label: "Data Logger", icon: Database },
    { id: "faults", label: "Fault Injection", icon: AlertTriangle },
  ]

  const renderContent = () => {
    switch (activeTab) {
      case "dashboard":
        return <Dashboard systemStatus={systemStatus} alerts={alerts} analytics={analytics} />
      case "mtp":
        return <MTPManager onMTPLoaded={(loaded) => setSystemStatus((prev) => ({ ...prev, mtpLoaded: loaded }))} />
      case "nodes":
        return <OPCUANodes serverRunning={systemStatus.opcuaServer === "running"} />
      case "editor":
        return <NodeEditor />
      case "charts":
        return <PerformanceCharts />
      case "logs":
        return <DataLogger />
      case "faults":
        return <FaultInjection onAlert={(alert) => setAlerts((prev) => [...prev, { ...alert, id: Date.now() }])} />
      default:
        return <Dashboard systemStatus={systemStatus} alerts={alerts} analytics={analytics} />
    }
  }

  return (
    <div className="min-h-screen bg-slate-50">
      {/* Header */}
      <header className="bg-white border-b border-slate-200 px-6 py-4">
        <div className="flex items-center justify-between">
          <div className="flex items-center space-x-2">
            <Server className="w-8 h-8 text-blue-600" />
            <div>
              <h1 className="text-2xl font-bold text-slate-900">simPEAly</h1>
              <p className="text-sm text-slate-600">Module Type Package Testing Platform</p>
            </div>
          </div>

          <div className="flex items-center gap-4">
            {/* Server Controls */}
            <div className="flex items-center gap-2">
              {systemStatus.opcuaServer === "running" ? (
                <button
                  onClick={stopServer}
                  className="flex items-center gap-2 px-4 py-2 bg-red-600 text-white rounded-lg hover:bg-red-700 transition-colors"
                >
                  <Pause className="w-4 h-4" />
                  <span>Stop Server</span>
                </button>
              ) : (
                <button
                  onClick={startServer}
                  className="flex items-center gap-2 px-4 py-2 bg-green-600 text-white rounded-lg hover:bg-green-700 transition-colors"
                >
                  <Play className="w-4 h-4" />
                  <span>Start Server</span>
                </button>
              )}
            </div>

            {/* Status Indicator */}
            <div className="flex items-center gap-2">
              {systemStatus.opcuaServer === "running" ? (
                <CheckCircle className="w-5 h-5 text-green-500" />
              ) : systemStatus.opcuaServer === "error" ? (
                <XCircle className="w-5 h-5 text-red-500" />
              ) : (
                <RefreshCw className="w-5 h-5 text-slate-400" />
              )}
              <span className="text-sm font-medium text-slate-700 capitalize">{systemStatus.opcuaServer}</span>
            </div>
          </div>
        </div>
      </header>

      <div className="flex">
        {/* Sidebar */}
        <aside className="w-64 bg-white border-r border-slate-200 min-h-screen">
          <nav className="p-4 grid gap-2">
            {tabs.map((tab) => {
              const Icon = tab.icon
              const isActive = activeTab === (tab.id as TabType)
              return (
                <button
                  key={tab.id}
                  onClick={() => setActiveTab(tab.id as TabType)}
                  className={`w-full flex items-center gap-3 px-4 py-3 rounded-lg transition-colors ${
                    isActive
                      ? "bg-blue-50 text-blue-700 border border-blue-200"
                      : "text-slate-600 hover:bg-slate-50 hover:text-slate-900"
                  }`}
                >
                  <Icon className="w-5 h-5" />
                  <span className="font-medium">{tab.label}</span>
                </button>
              )
            })}
          </nav>
        </aside>

        {/* Main Content */}
        <main className="flex-1 p-6">
          <div className="max-w-7xl mx-auto">{renderContent()}</div>
        </main>

        {/* Alert Panel */}
        <AlertPanel alerts={alerts} onDismiss={(id) => setAlerts((prev) => prev.filter((alert) => alert.id !== id))} />
      </div>
    </div>
  )
}
