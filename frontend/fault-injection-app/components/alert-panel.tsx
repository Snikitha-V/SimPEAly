"use client"

import type React from "react"
import { useState } from "react"
import { AlertTriangle, CheckCircle, XCircle, X, Clock, ChevronRight } from "lucide-react"

interface Alert {
  id: number
  type: "success" | "warning" | "error"
  message: string
  timestamp: Date
  severity: "low" | "medium" | "high"
}

interface AlertPanelProps {
  alerts: Alert[]
  onDismiss: (id: number) => void
}

const AlertPanel: React.FC<AlertPanelProps> = ({ alerts, onDismiss }) => {
  const [isExpanded, setIsExpanded] = useState(false)

  if (alerts.length === 0) {
    return null
  }

  const recentAlerts = alerts.slice(0, 5)
  const criticalAlerts = alerts.filter((alert) => alert.severity === "high" || alert.type === "error")

  const getAlertIcon = (type: string) => {
    switch (type) {
      case "success":
        return <CheckCircle className="w-4 h-4 text-green-600" />
      case "warning":
        return <AlertTriangle className="w-4 h-4 text-orange-600" />
      case "error":
        return <XCircle className="w-4 h-4 text-red-600" />
      default:
        return <AlertTriangle className="w-4 h-4 text-slate-400" />
    }
  }

  const getAlertColor = (type: string, severity: string) => {
    if (type === "error" || severity === "high") {
      return "border-red-200 bg-red-50"
    }
    if (type === "warning" || severity === "medium") {
      return "border-orange-200 bg-orange-50"
    }
    return "border-green-200 bg-green-50"
  }

  return (
    <div className="fixed right-4 top-20 w-80 z-50">
      {/* Alert Summary */}
      <div
        className={`bg-white rounded-lg shadow-lg border-2 cursor-pointer transition-all ${
          criticalAlerts.length > 0 ? "border-red-300" : "border-slate-300"
        }`}
        onClick={() => setIsExpanded(!isExpanded)}
      >
        <div className="p-4 flex items-center justify-between">
          <div className="flex items-center space-x-3">
            {criticalAlerts.length > 0 ? (
              <div className="relative">
                <XCircle className="w-6 h-6 text-red-600" />
                <div className="absolute -top-1 -right-1 w-3 h-3 bg-red-600 rounded-full animate-pulse" />
              </div>
            ) : (
              <AlertTriangle className="w-6 h-6 text-orange-600" />
            )}
            <div>
              <div className="font-semibold text-slate-900">
                {alerts.length} Alert{alerts.length !== 1 ? "s" : ""}
              </div>
              <div className="text-xs text-slate-500">
                {criticalAlerts.length > 0 && `${criticalAlerts.length} critical`}
              </div>
            </div>
          </div>
          <ChevronRight className={`w-4 h-4 text-slate-400 transition-transform ${isExpanded ? "rotate-90" : ""}`} />
        </div>
      </div>

      {/* Expanded Alert List */}
      {isExpanded && (
        <div className="mt-2 bg-white rounded-lg shadow-lg border border-slate-200 max-h-96 overflow-y-auto">
          <div className="p-4 border-b border-slate-200">
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-slate-900">System Alerts</h3>
              <button
                onClick={(e) => {
                  e.stopPropagation()
                  setIsExpanded(false)
                }}
                className="text-slate-400 hover:text-slate-600"
              >
                <X className="w-4 h-4" />
              </button>
            </div>
          </div>

          <div className="divide-y divide-slate-200">
            {recentAlerts.map((alert) => (
              <div
                key={alert.id}
                className={`p-4 border-l-4 ${
                  alert.type === "error" || alert.severity === "high"
                    ? "border-l-red-500 bg-red-50"
                    : alert.type === "warning" || alert.severity === "medium"
                      ? "border-l-orange-500 bg-orange-50"
                      : "border-l-green-500 bg-green-50"
                }`}
              >
                <div className="flex items-start justify-between">
                  <div className="flex items-start space-x-3">
                    {getAlertIcon(alert.type)}
                    <div className="flex-1 min-w-0">
                      <p className="text-sm font-medium text-slate-900">{alert.message}</p>
                      <div className="flex items-center space-x-4 mt-1">
                        <div className="flex items-center space-x-1 text-xs text-slate-500">
                          <Clock className="w-3 h-3" />
                          <span>{alert.timestamp.toLocaleTimeString()}</span>
                        </div>
                        <span
                          className={`inline-flex items-center px-2 py-0.5 rounded-full text-xs font-medium ${
                            alert.severity === "high"
                              ? "bg-red-100 text-red-700"
                              : alert.severity === "medium"
                                ? "bg-orange-100 text-orange-700"
                                : "bg-green-100 text-green-700"
                          }`}
                        >
                          {alert.severity}
                        </span>
                      </div>
                    </div>
                  </div>
                  <button
                    onClick={(e) => {
                      e.stopPropagation()
                      onDismiss(alert.id)
                    }}
                    className="ml-2 text-slate-400 hover:text-slate-600"
                  >
                    <X className="w-3 h-3" />
                  </button>
                </div>
              </div>
            ))}
          </div>

          {alerts.length > 5 && (
            <div className="p-4 border-t border-slate-200 text-center">
              <p className="text-sm text-slate-500">{alerts.length - 5} more alerts...</p>
            </div>
          )}
        </div>
      )}
    </div>
  )
}

export default AlertPanel
