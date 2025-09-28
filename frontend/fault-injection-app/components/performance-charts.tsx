"use client"

import React, { useEffect, useMemo, useRef, useState } from "react"
import * as signalR from "@microsoft/signalr"
import { TrendingUp, TrendingDown, Activity, BarChart3 } from "lucide-react"
import {
  Chart as ChartJS,
  CategoryScale,
  LinearScale,
  PointElement,
  LineElement,
  Tooltip,
  Legend,
  Filler,
} from "chart.js"
import { Line } from "react-chartjs-2"
import { API_BASE } from "@/lib/utils"

ChartJS.register(CategoryScale, LinearScale, PointElement, LineElement, Tooltip, Legend, Filler)

interface PerformancePoint {
  timestamp: string
  value: number
}

interface PerformanceMetric {
  identifier: string
  name: string
  dataType: string
  namespace?: string
  accessMode?: string
  performanceTag?: string | null
  description?: string | null
  unit?: string | null
  currentValue: string
  numericValue: number | null
  isNumeric: boolean
  series: PerformancePoint[]
}

// We now drive performance view directly from OPC UA nodes instead of a bespoke /api/performance payload.
interface OpcUaNodePayload {
  nodeId: string
  identifier?: string
  displayName?: string
  dataType?: string
  value?: any
  namespaceUri?: string
  accessLevel?: string
}

interface HubLogEntry {
  id?: string
  identifier: string
  name: string
  value: string
  timestamp: string
  changeType: string
  dataType?: string
  namespace?: string
}

type Trend = "up" | "down" | "stable" | "na"

const MAX_POINTS = 240

const COLOR_PALETTE = [
  { border: "#2563eb", bg: "rgba(37,99,235,0.15)", text: "text-blue-600" },
  { border: "#dc2626", bg: "rgba(220,38,38,0.15)", text: "text-red-600" },
  { border: "#16a34a", bg: "rgba(22,163,74,0.15)", text: "text-green-600" },
  { border: "#9333ea", bg: "rgba(147,51,234,0.15)", text: "text-purple-600" },
  { border: "#f59e0b", bg: "rgba(245,158,11,0.15)", text: "text-amber-600" },
  { border: "#0ea5e9", bg: "rgba(14,165,233,0.15)", text: "text-sky-600" },
  { border: "#14b8a6", bg: "rgba(20,184,166,0.15)", text: "text-teal-600" },
]

const NUMERIC_TYPES = new Set([
  "double",
  "float",
  "real",
  "decimal",
  "number",
  "int",
  "int32",
  "int64",
  "integer",
  "long",
  "short",
  "byte",
])

const isNumericType = (dataType?: string | null) => {
  if (!dataType) return false
  return NUMERIC_TYPES.has(dataType.trim().toLowerCase())
}

const parseNumeric = (value: unknown): number | null => {
  if (typeof value === "number" && Number.isFinite(value)) return value
  if (typeof value === "string") {
    const trimmed = value.trim()
    if (!trimmed) return null
    const normalised = trimmed.replace(/,/g, "")
    const parsed = Number.parseFloat(normalised)
    return Number.isFinite(parsed) ? parsed : null
  }
  return null
}

const normaliseSeries = (raw: any): PerformancePoint[] => {
  if (!Array.isArray(raw)) return []
  const points: PerformancePoint[] = []
  for (const entry of raw) {
    const timestampRaw = entry?.timestamp ?? entry?.Timestamp ?? entry?.time ?? entry?.Time ?? Date.now()
    const timestamp =
      typeof timestampRaw === "string" ? timestampRaw : new Date(timestampRaw ?? Date.now()).toISOString()
    const valueRaw = entry?.value ?? entry?.Value ?? entry?.y ?? entry?.Y
    const value = parseNumeric(valueRaw)
    if (value === null) continue
    points.push({ timestamp, value })
  }
  points.sort((a, b) => new Date(a.timestamp).getTime() - new Date(b.timestamp).getTime())
  if (points.length > MAX_POINTS) {
    return points.slice(points.length - MAX_POINTS)
  }
  return points
}

const normaliseMetricResponse = (raw: any): PerformanceMetric | null => {
  if (!raw) return null
  const identifier =
    raw.identifier ?? raw.Identifier ?? raw.id ?? raw.Id ?? raw.nodeId ?? raw.NodeId ?? raw.key ?? raw.Key ?? ""
  if (!identifier) return null

  const dataType = raw.dataType ?? raw.DataType ?? "String"
  const currentValueRaw = raw.currentValue ?? raw.CurrentValue ?? raw.value ?? raw.Value ?? ""
  const currentValue =
    typeof currentValueRaw === "string" ? currentValueRaw : currentValueRaw?.toString?.() ?? String(currentValueRaw ?? "")

  const numericValueRaw = raw.numericValue ?? raw.NumericValue
  let numericValue =
    typeof numericValueRaw === "number" && Number.isFinite(numericValueRaw)
      ? numericValueRaw
      : parseNumeric(currentValueRaw)

  const seriesSource = raw.series ?? raw.Series
  const series = normaliseSeries(seriesSource)

  if (numericValue === null && series.length > 0) {
    numericValue = series[series.length - 1].value
  }

  const numericHint = raw.isNumeric ?? raw.IsNumeric
  const isNumeric =
    typeof numericHint === "boolean" ? numericHint : isNumericType(dataType) && (numericValue !== null || series.length > 0)

  return {
    identifier,
    name: raw.name ?? raw.Name ?? identifier,
    dataType,
    namespace: raw.namespace ?? raw.Namespace ?? undefined,
    accessMode: raw.accessMode ?? raw.AccessMode ?? undefined,
    performanceTag: raw.performanceTag ?? raw.PerformanceTag ?? null,
    description: raw.description ?? raw.Description ?? null,
    unit: raw.unit ?? raw.Unit ?? null,
    currentValue,
    numericValue: numericValue ?? null,
    isNumeric,
    series,
  }
}

const normaliseHubEntry = (row: any): HubLogEntry => {
  const timestampRaw = row?.timestamp ?? row?.Timestamp ?? row?.time ?? row?.Time ?? Date.now()
  const timestamp = typeof timestampRaw === "string" ? timestampRaw : new Date(timestampRaw ?? Date.now()).toISOString()

  return {
    id: row?.id ?? row?.Id,
    identifier: row?.identifier ?? row?.Identifier ?? row?.nodeId ?? row?.NodeId ?? "",
    name: row?.name ?? row?.Name ?? row?.nodeName ?? row?.NodeName ?? "",
    value: String(row?.value ?? row?.Value ?? ""),
    timestamp,
    changeType: row?.changeType ?? row?.ChangeType ?? "subscription",
    dataType: row?.dataType ?? row?.DataType ?? "",
    namespace: row?.namespace ?? row?.Namespace ?? "",
  }
}

const getTrend = (metric: PerformanceMetric): Trend => {
  if (!metric.isNumeric) return "na"
  const points = metric.series
  if (points.length < 2) return "stable"
  const diff = points[points.length - 1].value - points[points.length - 2].value
  if (diff > 0.1) return "up"
  if (diff < -0.1) return "down"
  return "stable"
}

const renderTrendIcon = (trend: Trend) => {
  if (trend === "up") return <TrendingUp className="w-4 h-4 text-green-600" />
  if (trend === "down") return <TrendingDown className="w-4 h-4 text-red-600" />
  if (trend === "stable") return <Activity className="w-4 h-4 text-slate-500" />
  return <Activity className="w-4 h-4 text-slate-400" />
}

const trendLabel = (trend: Trend) => {
  switch (trend) {
    case "up":
      return "↗ Increasing"
    case "down":
      return "↘ Decreasing"
    case "stable":
      return "→ Stable"
    default:
      return "Not numeric"
  }
}

const PerformanceCharts: React.FC = () => {
  const [metrics, setMetrics] = useState<Record<string, PerformanceMetric>>({})
  const [order, setOrder] = useState<string[]>([])
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const selectedIdRef = useRef<string | null>(null)

  useEffect(() => {
    selectedIdRef.current = selectedId
  }, [selectedId])

  useEffect(() => {
    const fetchInitialNodes = async () => {
      try {
        const res = await fetch(`${API_BASE}/api/opcua/nodes`)
        if (!res.ok) throw new Error(`Failed to load OPC UA nodes (${res.status})`)
        const arr: OpcUaNodePayload[] = await res.json()

        const nextMetrics: Record<string, PerformanceMetric> = {}
        const nextOrder: string[] = []
        let firstNumeric: string | null = null

        for (const n of arr) {
          const identifier = n.identifier || n.nodeId
          if (!identifier) continue
          const dataType = n.dataType || "String"
          const valueStr = n.value != null ? String(n.value) : ""
          const numVal = parseNumeric(n.value)
          const numeric = numVal !== null && isNumericType(dataType)
          const metric: PerformanceMetric = {
            identifier,
            name: n.displayName || identifier,
            dataType,
            namespace: n.namespaceUri,
            accessMode: n.accessLevel,
            performanceTag: null,
            description: null,
            unit: null,
            currentValue: valueStr,
            numericValue: numeric ? numVal : null,
            isNumeric: numeric,
            series: numeric && numVal !== null ? [{ timestamp: new Date().toISOString(), value: numVal }] : [],
          }
          nextMetrics[identifier] = metric
          nextOrder.push(identifier)
          if (!firstNumeric && metric.isNumeric) firstNumeric = identifier
        }

        setMetrics(nextMetrics)
        setOrder(nextOrder)
        setSelectedId(prev => {
          if (prev && nextMetrics[prev]) return prev
          if (firstNumeric) return firstNumeric
          return nextOrder[0] ?? null
        })
      } catch (e) {
        console.error("Failed to fetch OPC UA nodes for performance view", e)
      }
    }
    fetchInitialNodes()
  }, [])

  useEffect(() => {
    // Use unified hub path (prefer /simulationHub if available, fallback to legacy)
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`${API_BASE}/simulationHub`)
      .withAutomaticReconnect()
      .build()

    connection.on("ReceiveUpdate", payload => {
      const entry = normaliseHubEntry(payload)
      if (!entry.identifier) return

  const numericValue = parseNumeric(entry.value)
  const numericType = isNumericType(entry.dataType)

      let createdMetric = false
      let becameNumeric = false

      setMetrics(prev => {
        const existing = prev[entry.identifier]
        const base: PerformanceMetric =
          existing ??
          {
            identifier: entry.identifier,
            name: entry.name || entry.identifier,
            dataType: entry.dataType || "String",
            namespace: entry.namespace,
            accessMode: undefined,
            performanceTag: null,
            description: null,
            unit: null,
            currentValue: entry.value,
            numericValue: null,
            isNumeric: numericType && numericValue !== null,
            series: [],
          }

        if (!existing) {
          createdMetric = true
        }

        const next: PerformanceMetric = {
          ...base,
          name: entry.name || base.name,
          dataType: entry.dataType || base.dataType,
          namespace: entry.namespace || base.namespace,
          currentValue: entry.value ?? "",
        }

        const shouldTreatAsNumeric = numericType || base.isNumeric || existing?.isNumeric
        if (numericValue !== null && shouldTreatAsNumeric) {
          const series = [...(existing?.series ?? base.series)]
          // Append point only if changed or last point older than 3s to reduce noise
          const last = series.at(-1)
          if (!last || last.value !== numericValue || (Date.now() - new Date(last.timestamp).getTime()) > 3000) {
            series.push({ timestamp: entry.timestamp, value: numericValue })
          }
          if (series.length > MAX_POINTS) {
            series.splice(0, series.length - MAX_POINTS)
          }

          next.series = series
          next.numericValue = numericValue
          next.isNumeric = true

          if (!existing?.isNumeric) {
            becameNumeric = true
          }
        } else {
          next.series = shouldTreatAsNumeric ? [...(existing?.series ?? base.series)] : []
          next.numericValue = shouldTreatAsNumeric ? existing?.numericValue ?? base.numericValue ?? null : null
          next.isNumeric = shouldTreatAsNumeric && (next.series.length > 0 || next.numericValue !== null)
        }

        return { ...prev, [entry.identifier]: next }
      })

      if (createdMetric) {
        setOrder(prev => (prev.includes(entry.identifier) ? prev : [...prev, entry.identifier]))
      }

      if (selectedIdRef.current == null && (becameNumeric || (numericType && numericValue !== null))) {
        setSelectedId(entry.identifier)
      }
    })

    connection.start().then(() => {
      // Try subscribe all semantics if backend exposes it
      connection.invoke("SubscribeAll").catch(() => undefined)
      // If we currently have no metrics (likely AML failed to load -> empty repository),
      // use the hub snapshot + personal stream fallback the backend provides.
      if (Object.keys(metrics).length === 0) {
        ;(async () => {
          try {
            const snapshot: any[] = await connection.invoke("GetCurrentValues", 50).catch(() => [])
            if (Array.isArray(snapshot) && snapshot.length) {
              setMetrics(prev => {
                const next = { ...prev }
                const nextOrder: string[] = []
                let firstNumeric: string | null = null
                for (const raw of snapshot) {
                  const identifier = raw.Identifier || raw.identifier
                  if (!identifier) continue
                  const dataType = raw.DataType || raw.dataType || "String"
                  const value = raw.Value || raw.value
                  const name = raw.name || raw.Name || identifier
                  const numVal = parseNumeric(value)
                  const numeric = numVal !== null && isNumericType(dataType)
                  next[identifier] = {
                    identifier,
                    name,
                    dataType,
                    namespace: raw.Namespace || raw.namespace,
                    accessMode: undefined,
                    performanceTag: raw.performanceTag || null,
                    description: null,
                    unit: null,
                    currentValue: value != null ? String(value) : "",
                    numericValue: numeric ? numVal : null,
                    isNumeric: numeric,
                    series: numeric && numVal !== null ? [{ timestamp: new Date().toISOString(), value: numVal }] : [],
                  }
                  nextOrder.push(identifier)
                  if (!firstNumeric && numeric) firstNumeric = identifier
                }
                setOrder(o => (o.length ? o : nextOrder))
                setSelectedId(sel => {
                  if (sel && next[sel]) return sel
                  if (firstNumeric) return firstNumeric
                  return nextOrder[0] || null
                })
                return next
              })
            }
            // Start personal stream to keep synthetic values flowing
            await connection.invoke("StartPersonalStream", 1000, 5).catch(() => undefined)
          } catch (err) {
            console.warn("Fallback snapshot/personal stream failed", err)
          }
        })()
      }
    }).catch(err => console.error("SignalR connection error (performance)", err))

    return () => {
      // Attempt to stop personal stream gracefully
      connection.invoke("StopPersonalStream").catch(() => undefined)
      connection.stop().catch(() => undefined)
    }
  }, [])

  const metricList = useMemo(
    () => order.map(identifier => metrics[identifier]).filter((metric): metric is PerformanceMetric => Boolean(metric)),
    [metrics, order]
  )

  const selectedMetric = selectedId ? metrics[selectedId] : undefined
  const selectedSeries = selectedMetric?.isNumeric ? selectedMetric.series : []

  const getMetricStyle = (identifier: string) => {
    const index = Math.max(order.indexOf(identifier), 0)
    return COLOR_PALETTE[index % COLOR_PALETTE.length]
  }

  const getDisplayLabel = (metric: PerformanceMetric) => metric.performanceTag ?? metric.name ?? metric.identifier

  const formatValue = (metric: PerformanceMetric) => {
    if (metric.isNumeric && metric.numericValue !== null && Number.isFinite(metric.numericValue)) {
      return metric.numericValue.toFixed(2)
    }
    return metric.currentValue?.length ? metric.currentValue : "—"
  }

  const renderChart = () => {
    if (!selectedMetric) {
      return (
        <div className="h-64 flex items-center justify-center text-sm text-slate-500 bg-slate-50 rounded-lg">
          Select a variable to view its trend.
        </div>
      )
    }

    if (!selectedMetric.isNumeric) {
      return (
        <div className="h-64 flex flex-col items-center justify-center text-sm text-slate-500 bg-slate-50 rounded-lg">
          <span className="font-medium text-slate-600">{getDisplayLabel(selectedMetric)}</span>
          <span>This variable is non-numeric. Latest value: {selectedMetric.currentValue || "—"}</span>
        </div>
      )
    }

    if (selectedSeries.length === 0) {
      return (
        <div className="h-64 flex items-center justify-center text-sm text-slate-500 bg-slate-50 rounded-lg">
          Waiting for samples...
        </div>
      )
    }

    const labels = selectedSeries.map(point => new Date(point.timestamp).toLocaleTimeString())
    const values = selectedSeries.map(point => point.value)
    const { border, bg } = getMetricStyle(selectedMetric.identifier)

    const chartData = {
      labels,
      datasets: [
        {
          label: getDisplayLabel(selectedMetric),
          data: values,
          borderColor: border,
          backgroundColor: bg,
          fill: true,
          tension: 0.35,
          pointRadius: 2,
          pointHoverRadius: 4,
        },
      ],
    }

    const options = {
      responsive: true,
      maintainAspectRatio: false as const,
      interaction: { mode: "index" as const, intersect: false },
      plugins: {
        legend: { display: false },
        tooltip: {
          callbacks: {
            label: (ctx: any) => {
              const value = ctx.parsed.y
              const unit = selectedMetric.unit ?? ""
              return unit ? `${value?.toFixed?.(2)} ${unit}` : `${value?.toFixed?.(2)}`
            },
          },
        },
      },
      scales: {
        x: {
          grid: { display: false },
          ticks: { maxRotation: 0, autoSkip: true, maxTicksLimit: 8 },
        },
        y: {
          grid: { color: "#e2e8f0" },
          ticks: { precision: 2 },
        },
      },
    }

    return (
      <div className="relative h-64 bg-slate-50 rounded-lg p-4">
        <Line data={chartData} options={options} />
      </div>
    )
  }

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <h2 className="text-3xl font-bold text-slate-900">Performance Analytics</h2>
        <p className="text-slate-600">Live variables parsed from AutomationML & OPC UA telemetry</p>
      </div>

      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-6">
        {metricList.map(metric => {
          const trend = getTrend(metric)
          const value = formatValue(metric)
          const style = getMetricStyle(metric.identifier)
          const isSelected = selectedId === metric.identifier

          return (
            <div
              key={metric.identifier}
              className={`bg-white rounded-xl shadow-sm border-2 cursor-pointer transition-colors ${
                isSelected ? "border-blue-300 bg-blue-50" : "border-slate-200 hover:border-slate-300"
              }`}
              onClick={() => setSelectedId(metric.identifier)}
            >
              <div className="p-6 space-y-3">
                <div className="flex items-center justify-between">
                  <div>
                    <h3 className="text-sm font-medium text-slate-600">{getDisplayLabel(metric)}</h3>
                    <p className="text-xs text-slate-500">{metric.identifier}</p>
                  </div>
                  <span className="px-2 py-1 text-[11px] font-semibold rounded-full bg-slate-100 text-slate-600">
                    {metric.dataType || "Unknown"}
                  </span>
                </div>
                <div className="flex items-baseline space-x-2">
                  <span className={`text-3xl font-bold ${isSelected ? "text-blue-700" : style.text}`}>
                    {value}
                  </span>
                  {metric.unit ? <span className="text-sm text-slate-500">{metric.unit}</span> : null}
                </div>
                <div className="text-xs text-slate-500 flex items-center justify-between">
                  <span>{metric.name}</span>
                  <span className="flex items-center gap-1">
                    {renderTrendIcon(trend)}
                    {trendLabel(trend)}
                  </span>
                </div>
              </div>
            </div>
          )
        })}
      </div>

      <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6 space-y-6">
        <div className="flex items-center justify-between">
          <div className="flex items-center space-x-2">
            <BarChart3 className="w-5 h-5 text-blue-600" />
            <h3 className="text-lg font-semibold text-slate-900">
              {selectedMetric ? getDisplayLabel(selectedMetric) : "Select a variable"} Trend
            </h3>
          </div>
          <div className="flex items-center space-x-4">
            <div className="text-sm text-slate-500">
              Last {Math.min(MAX_POINTS, selectedSeries.length)} samples
            </div>
            <div className="flex items-center space-x-2">
              <div className="w-3 h-3 bg-blue-600 rounded-full" />
              <span className="text-sm text-slate-600">Live Data</span>
            </div>
          </div>
        </div>

        {renderChart()}

        {selectedMetric ? (
          <div className="grid grid-cols-1 md:grid-cols-4 gap-4 text-sm text-slate-600">
            <div>
              <span className="font-semibold text-slate-700">Identifier</span>
              <p>{selectedMetric.identifier}</p>
            </div>
            <div>
              <span className="font-semibold text-slate-700">Data Type</span>
              <p>{selectedMetric.dataType}</p>
            </div>
            <div>
              <span className="font-semibold text-slate-700">Access</span>
              <p>{selectedMetric.accessMode ?? "Unknown"}</p>
            </div>
            <div>
              <span className="font-semibold text-slate-700">Namespace</span>
              <p className="truncate" title={selectedMetric.namespace}>
                {selectedMetric.namespace ?? "—"}
              </p>
            </div>
          </div>
        ) : null}

        {selectedMetric?.isNumeric && selectedSeries.length > 0 ? (
          <div className="flex justify-between items-center text-xs text-slate-500">
            <span>{new Date(selectedSeries[0].timestamp).toLocaleTimeString()}</span>
            <span>Time</span>
            <span>{new Date(selectedSeries[selectedSeries.length - 1].timestamp).toLocaleTimeString()}</span>
          </div>
        ) : null}
      </div>

      <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
        <h3 className="text-lg font-semibold text-slate-900 mb-4">Statistical Summary</h3>
        {metricList.some(metric => metric.isNumeric) ? (
          <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-6">
            {metricList
              .filter(metric => metric.isNumeric)
              .map(metric => {
                const values = metric.series.length
                  ? metric.series.map(point => point.value)
                  : metric.numericValue !== null
                    ? [metric.numericValue]
                    : []

                const latest = values.at(-1) ?? metric.numericValue ?? 0
                const avg = values.length
                  ? values.reduce((acc, value) => acc + value, 0) / values.length
                  : metric.numericValue ?? 0
                const max = values.length ? Math.max(...values) : metric.numericValue ?? 0
                const min = values.length ? Math.min(...values) : metric.numericValue ?? 0

                return (
                  <div key={metric.identifier} className="space-y-2">
                    <h4 className="text-sm font-medium text-slate-700">
                      {getDisplayLabel(metric)}
                    </h4>
                    <div className="space-y-1 text-sm">
                      <div className="flex justify-between">
                        <span className="text-slate-600">Current</span>
                        <span className="font-medium">
                          {latest?.toFixed?.(2)} {metric.unit ?? ""}
                        </span>
                      </div>
                      <div className="flex justify-between">
                        <span className="text-slate-600">Average</span>
                        <span className="font-medium">
                          {avg?.toFixed?.(2)} {metric.unit ?? ""}
                        </span>
                      </div>
                      <div className="flex justify-between">
                        <span className="text-slate-600">Max</span>
                        <span className="font-medium">
                          {max?.toFixed?.(2)} {metric.unit ?? ""}
                        </span>
                      </div>
                      <div className="flex justify-between">
                        <span className="text-slate-600">Min</span>
                        <span className="font-medium">
                          {min?.toFixed?.(2)} {metric.unit ?? ""}
                        </span>
                      </div>
                    </div>
                  </div>
                )
              })}
          </div>
        ) : (
          <p className="text-sm text-slate-500">No numeric metrics available yet. Update a numeric variable to see statistics.</p>
        )}
      </div>
    </div>
  )
}

export default PerformanceCharts
