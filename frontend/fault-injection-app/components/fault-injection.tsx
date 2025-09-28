"use client"

import type React from "react"
import { useCallback, useEffect, useMemo, useRef, useState } from "react"
import { AlertTriangle, Zap, Clock, Play, Pause, Settings, Activity, XCircle, RefreshCw } from "lucide-react"

import { API_BASE } from "@/lib/utils"

type FaultType = "value_error" | "communication_loss" | "timeout" | "quality_degradation"
type Severity = "low" | "medium" | "high"

type ChangeKind = "boost" | "degrade" | "override"

interface FaultScenario {
  id: string
  name: string
  description: string
  faultType: FaultType
  severity: Severity
  duration: number
  parameters: Record<string, any>
  isActive: boolean
  startTime?: Date
  nodeIdentifier?: string
  nodeName?: string
  nodeHint?: string
  restoreValue?: string
  targetValue?: string
  lastChangeKind?: ChangeKind
}

interface FaultInjectionProps {
  onAlert: (alert: {
    type: "success" | "warning" | "error"
    message: string
    timestamp: Date
    severity: Severity
  }) => void
}

interface OpcNode {
  identifier: string
  name: string
  namespace?: string
  dataType: string
  value: string
  access: number
  minValue?: number
  maxValue?: number
  step?: number
}

const NUMERIC_TYPES = new Set([
  "double",
  "float",
  "real",
  "decimal",
  "number",
  "int",
  "int16",
  "int32",
  "int64",
  "integer",
  "long",
  "short",
  "byte",
])

const INITIAL_SCENARIOS: FaultScenario[] = [
  {
    id: "temp_boost",
    name: "Temperature Boost",
    description: "Push the temperature sensor to the upper operating limit.",
    faultType: "value_error",
    severity: "high",
    duration: 45,
    parameters: {},
    isActive: false,
    nodeHint: "temperature",
  },
  {
    id: "pressure_overdrive",
    name: "Pressure Overdrive",
    description: "Drive the pressure sensor towards its configured maximum.",
    faultType: "value_error",
    severity: "medium",
    duration: 40,
    parameters: {},
    isActive: false,
    nodeHint: "pressure",
  },
  {
    id: "flow_spike",
    name: "Flow Rate Surge",
    description: "Introduce a surge in flow rate to stress downstream logic.",
    faultType: "value_error",
    severity: "high",
    duration: 30,
    parameters: {},
    isActive: false,
    nodeHint: "flow",
  },
  {
    id: "quality_drop",
    name: "Data Quality Degradation",
    description: "Push the value to the minimum and flag poor quality.",
    faultType: "quality_degradation",
    severity: "medium",
    duration: 60,
    parameters: {},
    isActive: false,
    nodeHint: "quality",
  },
]

const toNumber = (value: any): number | undefined => {
  if (typeof value === "number") return Number.isFinite(value) ? value : undefined
  if (typeof value === "string" && value.trim().length > 0) {
    const parsed = Number.parseFloat(value)
    return Number.isFinite(parsed) ? parsed : undefined
  }
  return undefined
}

const normaliseNode = (raw: any): OpcNode => {
  const identifier = raw.identifier ?? raw.Identifier ?? raw.nodeId ?? ""
  const name = raw.name ?? raw.Name ?? raw.displayName ?? identifier
  const namespace = raw.namespace ?? raw.namespaceUri ?? raw.Namespace ?? undefined
  const dataType = raw.dataType ?? raw.DataType ?? "String"
  const accessRaw = raw.access ?? raw.Access ?? raw.accessLevel ?? 1
  const access = typeof accessRaw === "number" ? accessRaw : Number.parseInt(String(accessRaw), 10) || 1

  return {
    identifier,
    name,
    namespace,
    dataType,
    value: String(raw.value ?? raw.Value ?? ""),
    access,
    minValue: toNumber(raw.minValue ?? raw.MinValue),
    maxValue: toNumber(raw.maxValue ?? raw.MaxValue),
    step: toNumber(raw.step ?? raw.Step),
  }
}

const isNumericType = (type?: string) => {
  if (!type) return false
  return NUMERIC_TYPES.has(type.trim().toLowerCase())
}

const parseNumeric = (value: string) => {
  const parsed = Number.parseFloat(value)
  return Number.isFinite(parsed) ? parsed : undefined
}

const formatNumberForType = (value: number, dataType: string) => {
  const lower = dataType.toLowerCase()
  if (lower.includes("int")) {
    return Math.round(value).toString()
  }
  if (lower.includes("byte")) {
    return Math.max(0, Math.min(255, Math.round(value))).toString()
  }
  return Number(value.toFixed(4)).toString()
}

const FaultInjection: React.FC<FaultInjectionProps> = ({ onAlert }) => {
  const [nodes, setNodes] = useState<OpcNode[]>([])
  const [scenarios, setScenarios] = useState<FaultScenario[]>(INITIAL_SCENARIOS)
  const [showCreateForm, setShowCreateForm] = useState(false)
  const [newScenario, setNewScenario] = useState<FaultScenario>({
    id: "new",
    name: "",
    description: "",
    faultType: "value_error",
    severity: "medium",
    duration: 30,
    parameters: {},
    isActive: false,
  })
  const [processing, setProcessing] = useState<Record<string, boolean>>({})
  const [refreshing, setRefreshing] = useState(false)
  const timeoutsRef = useRef<Record<string, ReturnType<typeof setTimeout>>>({})

  const writableNodes = useMemo(() => nodes.filter(node => node.access === 2 || node.access === 3), [nodes])
  const nodeMap = useMemo(() => new Map(nodes.map(node => [node.identifier, node])), [nodes])

  const ensureScenarioDefaults = useCallback(
    (list: FaultScenario[], availableNodes: OpcNode[]) =>
      list.map(scenario => {
        if (scenario.nodeIdentifier && nodeMap.has(scenario.nodeIdentifier)) {
          const node = nodeMap.get(scenario.nodeIdentifier)!
          return scenario.nodeName === node.name ? scenario : { ...scenario, nodeName: node.name }
        }

        const hint = scenario.nodeHint?.toLowerCase() ?? ""
        if (!hint && !scenario.nodeName) {
          return scenario
        }

        const candidate = availableNodes.find(node => {
          const name = node.name.toLowerCase()
          return name.includes(hint) || name.includes((scenario.nodeName ?? "").toLowerCase())
        })

        return candidate
          ? { ...scenario, nodeIdentifier: candidate.identifier, nodeName: candidate.name }
          : scenario
      }),
    [nodeMap]
  )

  const fetchNodes = useCallback(async () => {
    setRefreshing(true)
    try {
      // Primary: AML items (full metadata)
      let res = await fetch(`${API_BASE}/api/aml/items`)
      let mapped: OpcNode[] = []
      if (res.ok) {
        const payload = await res.json()
        mapped = Array.isArray(payload) ? payload.map(normaliseNode) : []
      }

      // Fallback: if empty (e.g., AML failed to parse), derive from /api/opcua/nodes (simulation set)
      if (mapped.length === 0) {
        try {
          res = await fetch(`${API_BASE}/api/opcua/nodes`)
          if (res.ok) {
            const alt = await res.json()
            mapped = Array.isArray(alt)
              ? alt.map(n =>
                  normaliseNode({
                    identifier: n.identifier || n.nodeId,
                    name: n.displayName || n.name,
                    dataType: n.dataType,
                    value: n.value,
                    namespace: n.namespaceUri,
                    access: n.accessLevel === "ReadWrite" ? 3 : 1,
                  }),
                )
              : []
          }
        } catch {
          /* ignore */
        }
      }

      // Final safety: if still empty, create a tiny synthetic writable demo set so fault injection works.
      if (mapped.length === 0) {
        const now = Date.now()
        mapped = [0, 1, 2].map(i => ({
          identifier: `Demo.Fault.${i}`,
          name: `Demo Fault ${i}`,
          namespace: "demo://synthetic",
          dataType: "Double",
          value: (20 + i * 5).toString(),
          access: 3,
          minValue: 0,
          maxValue: 100,
          step: 1,
        }))
        console.warn("Using synthetic demo nodes for fault injection (empty repository)")
      }
      setNodes(mapped)
      setScenarios(prev => ensureScenarioDefaults(prev, mapped))
    } catch (error) {
      console.error("Failed to fetch AML items", error)
      onAlert({
        type: "error",
        message: error instanceof Error ? error.message : "Failed to load OPC UA nodes",
        timestamp: new Date(),
        severity: "medium",
      })
    } finally {
      setRefreshing(false)
    }
  }, [ensureScenarioDefaults, onAlert])

  useEffect(() => {
    fetchNodes().catch(() => undefined)
  }, [fetchNodes])

  useEffect(() => {
    return () => {
      Object.values(timeoutsRef.current).forEach(clearTimeout)
    }
  }, [])

  useEffect(() => {
    if (writableNodes.length === 0) return
    setNewScenario(prev => {
      if (prev.nodeIdentifier) return prev
      const node = writableNodes[0]
      return { ...prev, nodeIdentifier: node.identifier, nodeName: node.name }
    })
  }, [writableNodes])

  const setScenarioProcessing = (scenarioId: string, value: boolean) => {
    setProcessing(prev => {
      const next = { ...prev }
      if (value) {
        next[scenarioId] = true
      } else {
        delete next[scenarioId]
      }
      return next
    })
  }

  const writeNodeValue = useCallback(async (identifier: string, value: string) => {
    const res = await fetch(`${API_BASE}/api/aml/items/${encodeURIComponent(identifier)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ value, clientId: "fault-injection" }),
    })

    if (!res.ok) {
      let reason = `${res.status} ${res.statusText}`
      try {
        const payload = await res.json()
        if (payload?.error) reason = payload.error
      } catch {
        /* ignore */
      }
      throw new Error(`Failed to write ${identifier}: ${reason}`)
    }

    const payload = await res.json()
    return normaliseNode(payload)
  }, [])

  const scheduleAutoStop = (scenarioId: string, durationSeconds: number) => {
    if (durationSeconds <= 0) return
    const timeoutId = setTimeout(() => {
      deactivateScenario(scenarioId, true).catch(() => undefined)
    }, durationSeconds * 1000)
    timeoutsRef.current[scenarioId] = timeoutId
  }

  const applyNodeUpdate = (node: OpcNode) => {
    setNodes(prev => prev.map(existing => (existing.identifier === node.identifier ? node : existing)))
  }

  const generateFaultValue = (scenario: FaultScenario, node: OpcNode): { value: string; kind: ChangeKind } => {
    const lowerType = node.dataType.toLowerCase()
    const currentNumeric = parseNumeric(node.value)
    const rangeMax = node.maxValue ?? (currentNumeric !== undefined ? Math.max(currentNumeric * 1.8, currentNumeric + 50) : undefined)
    const rangeMin = node.minValue ?? (currentNumeric !== undefined ? Math.min(currentNumeric * 0.2, currentNumeric - 50) : undefined)

    switch (scenario.faultType) {
      case "value_error": {
        if (!isNumericType(node.dataType) || currentNumeric === undefined) {
          return { value: `${node.value}_BOOST`, kind: "boost" as ChangeKind }
        }
        const max = rangeMax ?? currentNumeric * 2
        const min = rangeMin ?? currentNumeric
        const severityFactor = scenario.severity === "high" ? 1 : scenario.severity === "medium" ? 0.7 : 0.4
        const boosted = min + (max - min) * severityFactor
        const formatted = formatNumberForType(boosted, lowerType)
        return { value: formatted, kind: "boost" as ChangeKind }
      }
      case "quality_degradation": {
        if (!isNumericType(node.dataType) || currentNumeric === undefined) {
          return { value: "QUALITY:BAD", kind: "degrade" as ChangeKind }
        }
        const min = rangeMin ?? Math.min(currentNumeric * 0.2, currentNumeric - Math.abs(currentNumeric) * 0.6)
        const formatted = formatNumberForType(min, lowerType)
        return { value: formatted, kind: "degrade" as ChangeKind }
      }
      case "communication_loss":
        return { value: "NaN", kind: "override" as ChangeKind }
      case "timeout":
        return { value: "TIMEOUT", kind: "override" as ChangeKind }
      default:
        return { value: node.value, kind: "override" as ChangeKind }
    }
  }

  const activateScenario = async (scenarioId: string) => {
    const scenario = scenarios.find(s => s.id === scenarioId)
    if (!scenario || scenario.isActive) return

    const identifier = scenario.nodeIdentifier
    if (!identifier) {
      onAlert({
        type: "warning",
        message: `Select a target node before activating ${scenario.name}`,
        timestamp: new Date(),
        severity: "medium",
      })
      return
    }

    const node = nodeMap.get(identifier)
    if (!node) {
      onAlert({
        type: "error",
        message: `Node ${identifier} is no longer available. Refresh AML items and try again.`,
        timestamp: new Date(),
        severity: "medium",
      })
      return
    }

    if (!(node.access === 2 || node.access === 3)) {
      onAlert({
        type: "warning",
        message: `${node.name} is not writable and cannot be faulted.`,
        timestamp: new Date(),
        severity: "medium",
      })
      return
    }

    setScenarioProcessing(scenarioId, true)

    try {
      const { value: targetValue, kind } = generateFaultValue(scenario, node)
      const updatedNode = await writeNodeValue(identifier, targetValue)
      applyNodeUpdate(updatedNode)

      setScenarios(prev =>
        prev.map(s =>
          s.id === scenarioId
            ? {
                ...s,
                isActive: true,
                startTime: new Date(),
                restoreValue: node.value,
                targetValue,
                lastChangeKind: kind,
                nodeName: updatedNode.name,
              }
            : s,
        ),
      )

      scheduleAutoStop(scenarioId, scenario.duration)

      const scenarioLabel = scenario.nodeName ?? updatedNode.name ?? scenario.name
      onAlert({
        type: "error",
        message: `Injected ${scenarioLabel}: ${updatedNode.name} → ${targetValue}`,
        timestamp: new Date(),
        severity: scenario.severity,
      })
    } catch (error) {
      console.error("Fault activation failed", error)
      onAlert({
        type: "error",
        message: error instanceof Error ? error.message : "Failed to activate fault scenario",
        timestamp: new Date(),
        severity: "medium",
      })
    } finally {
      setScenarioProcessing(scenarioId, false)
    }
  }

  const deactivateScenario = async (scenarioId: string, auto = false) => {
    const scenario = scenarios.find(s => s.id === scenarioId)
    if (!scenario || !scenario.isActive) return

    const identifier = scenario.nodeIdentifier
    const restoreValue = scenario.restoreValue

    if (timeoutsRef.current[scenarioId]) {
      clearTimeout(timeoutsRef.current[scenarioId])
      delete timeoutsRef.current[scenarioId]
    }

    if (!identifier || restoreValue === undefined) {
      setScenarios(prev =>
        prev.map(s => (s.id === scenarioId ? { ...s, isActive: false, startTime: undefined } : s)),
      )
      return
    }

    setScenarioProcessing(scenarioId, true)

    try {
      const updatedNode = await writeNodeValue(identifier, restoreValue)
      applyNodeUpdate(updatedNode)
      setScenarios(prev =>
        prev.map(s =>
          s.id === scenarioId
            ? { ...s, isActive: false, startTime: undefined, targetValue: undefined, lastChangeKind: undefined }
            : s,
        ),
      )

      const scenarioLabel = scenario.nodeName ?? updatedNode.name ?? scenario.name
      onAlert({
        type: "success",
        message: `${scenarioLabel} ${auto ? "auto-reset" : "stopped"}. ${updatedNode.name} restored to ${restoreValue}`,
        timestamp: new Date(),
        severity: "low",
      })
    } catch (error) {
      console.error("Fault deactivation failed", error)
      onAlert({
        type: "error",
        message: error instanceof Error ? error.message : "Failed to revert node value",
        timestamp: new Date(),
        severity: "medium",
      })
    } finally {
      setScenarioProcessing(scenarioId, false)
    }
  }

  const deleteScenario = async (scenarioId: string) => {
    const scenario = scenarios.find(s => s.id === scenarioId)
    if (scenario?.isActive) {
      await deactivateScenario(scenarioId)
    }
    setScenarios(prev => prev.filter(s => s.id !== scenarioId))
  }

  const createScenario = () => {
    if (!newScenario.name || !newScenario.description || !newScenario.nodeIdentifier) {
      onAlert({
        type: "warning",
        message: "Provide a name, description, and target node for the new scenario.",
        timestamp: new Date(),
        severity: "medium",
      })
      return
    }

    const scenario: FaultScenario = {
      ...newScenario,
      id: `scenario_${Date.now()}`,
      parameters: {},
      isActive: false,
    }

    setScenarios(prev => [...prev, scenario])
    setNewScenario({
      id: "new",
      name: "",
      description: "",
      faultType: "value_error",
      severity: "medium",
      duration: 30,
      parameters: {},
      isActive: false,
      nodeIdentifier: writableNodes[0]?.identifier,
      nodeName: writableNodes[0]?.name,
    })
    setShowCreateForm(false)

    onAlert({
      type: "success",
      message: `Created fault scenario: ${scenario.name}`,
      timestamp: new Date(),
      severity: "low",
    })
  }

  const activeScenarios = scenarios.filter(scenario => scenario.isActive)

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <h2 className="text-3xl font-bold text-slate-900">Fault Injection</h2>
        <div className="flex items-center space-x-3">
          <button
            onClick={() => fetchNodes().catch(() => undefined)}
            className="flex items-center gap-2 px-4 py-2 border border-slate-300 rounded-lg text-sm font-medium text-slate-700 hover:bg-slate-100 disabled:opacity-50"
            disabled={refreshing}
          >
            <RefreshCw className={`w-4 h-4 ${refreshing ? "animate-spin" : "text-slate-500"}`} />
            Refresh nodes
          </button>
          {activeScenarios.length > 0 && (
            <div className="flex items-center space-x-2 px-3 py-2 bg-red-100 text-red-700 rounded-lg">
              <AlertTriangle className="w-4 h-4" />
              <span className="text-sm font-medium">
                {activeScenarios.length} active fault{activeScenarios.length !== 1 ? "s" : ""}
              </span>
            </div>
          )}
          <button
            onClick={() => setShowCreateForm(prev => !prev)}
            className="flex items-center space-x-2 px-4 py-2 bg-blue-600 text-white rounded-lg hover:bg-blue-700 transition-colors"
          >
            <Settings className="w-4 h-4" />
            <span>Create Scenario</span>
          </button>
        </div>
      </div>

      {showCreateForm && (
        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <h3 className="text-lg font-semibold text-slate-900 mb-4">Create New Fault Scenario</h3>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-6">
            <div>
              <label className="block text-sm font-medium text-slate-700 mb-2">Name</label>
              <input
                type="text"
                value={newScenario.name}
                onChange={e => setNewScenario(prev => ({ ...prev, name: e.target.value }))}
                className="w-full px-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
                placeholder="Enter scenario name"
              />
            </div>
            <div>
              <label className="block text-sm font-medium text-slate-700 mb-2">Target Node</label>
              <select
                value={newScenario.nodeIdentifier ?? ""}
                onChange={e => {
                  const selected = nodeMap.get(e.target.value)
                  setNewScenario(prev => ({
                    ...prev,
                    nodeIdentifier: selected?.identifier,
                    nodeName: selected?.name,
                  }))
                }}
                className="w-full px-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
              >
                <option value="" disabled>
                  Select a writable node
                </option>
                {writableNodes.map(node => (
                  <option key={node.identifier} value={node.identifier}>
                    {node.name} ({node.identifier})
                  </option>
                ))}
              </select>
              {newScenario.nodeIdentifier && (
                <p className="mt-1 text-xs text-slate-500">
                  Current value: {nodeMap.get(newScenario.nodeIdentifier)?.value ?? "n/a"}
                </p>
              )}
            </div>
            <div>
              <label className="block text-sm font-medium text-slate-700 mb-2">Fault Type</label>
              <select
                value={newScenario.faultType}
                onChange={e => setNewScenario(prev => ({ ...prev, faultType: e.target.value as FaultType }))}
                className="w-full px-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
              >
                <option value="value_error">Value Boost</option>
                <option value="quality_degradation">Quality Degradation</option>
                <option value="communication_loss">Communication Loss</option>
                <option value="timeout">Timeout</option>
              </select>
            </div>
            <div>
              <label className="block text-sm font-medium text-slate-700 mb-2">Severity</label>
              <select
                value={newScenario.severity}
                onChange={e => setNewScenario(prev => ({ ...prev, severity: e.target.value as Severity }))}
                className="w-full px-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
              >
                <option value="low">Low</option>
                <option value="medium">Medium</option>
                <option value="high">High</option>
              </select>
            </div>
            <div className="md:col-span-2">
              <label className="block text-sm font-medium text-slate-700 mb-2">Description</label>
              <textarea
                value={newScenario.description}
                onChange={e => setNewScenario(prev => ({ ...prev, description: e.target.value }))}
                rows={3}
                className="w-full px-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
                placeholder="Describe the scenario"
              />
            </div>
            <div>
              <label className="block text-sm font-medium text-slate-700 mb-2">Duration (seconds)</label>
              <input
                type="number"
                min={1}
                max={3600}
                value={newScenario.duration}
                onChange={e => setNewScenario(prev => ({ ...prev, duration: Number.parseInt(e.target.value) || 30 }))}
                className="w-full px-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
              />
            </div>
          </div>
          <div className="flex items-center space-x-4 mt-6">
            <button
              onClick={createScenario}
              className="px-6 py-2 bg-blue-600 text-white rounded-lg hover:bg-blue-700 disabled:opacity-50 disabled:cursor-not-allowed"
              disabled={!newScenario.name || !newScenario.description || !newScenario.nodeIdentifier}
            >
              Create Scenario
            </button>
            <button
              onClick={() => setShowCreateForm(false)}
              className="px-6 py-2 border border-slate-300 text-slate-700 rounded-lg hover:bg-slate-50"
            >
              Cancel
            </button>
          </div>
        </div>
      )}

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        {scenarios.map(scenario => {
          const node = scenario.nodeIdentifier ? nodeMap.get(scenario.nodeIdentifier) : undefined
          const isProcessing = !!processing[scenario.id]
          const displayTitle = node?.name ?? scenario.nodeName ?? scenario.name
          const actionLabel = scenario.name && scenario.name !== displayTitle ? scenario.name : undefined
          return (
            <div
              key={scenario.id}
              className={`bg-white rounded-xl shadow-sm border-2 transition-colors ${
                scenario.isActive ? "border-red-300 bg-red-50" : "border-slate-200 hover:border-slate-300"
              }`}
            >
              <div className="p-6 space-y-4">
                <div className="flex items-start justify-between">
                  <div className="flex items-start space-x-3">
                    {(() => {
                      switch (scenario.faultType) {
                        case "value_error":
                          return <Zap className="w-5 h-5 text-red-600" />
                        case "communication_loss":
                          return <XCircle className="w-5 h-5 text-orange-600" />
                        case "timeout":
                          return <Clock className="w-5 h-5 text-yellow-600" />
                        case "quality_degradation":
                          return <Activity className="w-5 h-5 text-purple-600" />
                        default:
                          return <AlertTriangle className="w-5 h-5 text-slate-400" />
                      }
                    })()}
                    <div>
                      <h3 className="text-lg font-semibold text-slate-900">{displayTitle}</h3>
                      {actionLabel && (
                        <p className="text-xs text-slate-500 mt-0.5">Scenario: {actionLabel}</p>
                      )}
                      {scenario.description && (
                        <p className="text-sm text-slate-600 mt-1">{scenario.description}</p>
                      )}
                    </div>
                  </div>
                  <span
                    className={`inline-flex items-center px-2.5 py-0.5 rounded-full text-xs font-medium ${
                      scenario.severity === "high"
                        ? "text-red-600 bg-red-100"
                        : scenario.severity === "medium"
                        ? "text-yellow-600 bg-yellow-100"
                        : "text-green-600 bg-green-100"
                    }`}
                  >
                    {scenario.severity.toUpperCase()}
                  </span>
                </div>

                <div className="space-y-2 text-sm">
                  <div className="flex justify-between">
                    <span className="text-slate-600">Target Node:</span>
                    <span className="font-medium">
                      {node ? `${node.name} (${node.identifier})` : scenario.nodeIdentifier ?? "Not selected"}
                    </span>
                  </div>
                  {node && (
                    <>
                      <div className="flex justify-between">
                        <span className="text-slate-600">Current Value:</span>
                        <span className="font-mono">{node.value}</span>
                      </div>
                      {node.maxValue !== undefined && (
                        <div className="flex justify-between">
                          <span className="text-slate-600">Max Value:</span>
                          <span className="font-mono">{node.maxValue}</span>
                        </div>
                      )}
                    </>
                  )}
                  <div className="flex justify-between">
                    <span className="text-slate-600">Duration:</span>
                    <span className="font-medium">{scenario.duration}s</span>
                  </div>
                  {scenario.isActive && scenario.startTime && (
                    <div className="flex justify-between">
                      <span className="text-slate-600">Started:</span>
                      <span className="font-medium">{scenario.startTime.toLocaleTimeString()}</span>
                    </div>
                  )}
                  {scenario.targetValue && (
                    <div className="flex justify-between">
                      <span className="text-slate-600">Injected Value:</span>
                      <span className="font-mono">{scenario.targetValue}</span>
                    </div>
                  )}
                </div>

                <div className="flex items-center space-x-2">
                  {scenario.isActive ? (
                    <button
                      onClick={() => deactivateScenario(scenario.id)}
                      className="flex items-center space-x-2 px-4 py-2 bg-red-600 text-white rounded-lg hover:bg-red-700 transition-colors disabled:opacity-60"
                      disabled={isProcessing}
                    >
                      <Pause className="w-4 h-4" />
                      <span>{isProcessing ? "Stopping…" : "Stop"}</span>
                    </button>
                  ) : (
                    <button
                      onClick={() => activateScenario(scenario.id)}
                      className="flex items-center space-x-2 px-4 py-2 bg-green-600 text-white rounded-lg hover:bg-green-700 transition-colors disabled:opacity-60"
                      disabled={isProcessing || !scenario.nodeIdentifier}
                    >
                      <Play className="w-4 h-4" />
                      <span>{isProcessing ? "Applying…" : "Activate"}</span>
                    </button>
                  )}
                  <select
                    value={scenario.nodeIdentifier ?? ""}
                    onChange={e => {
                      const selected = nodeMap.get(e.target.value)
                      setScenarios(prev =>
                        prev.map(s =>
                          s.id === scenario.id
                            ? {
                                ...s,
                                nodeIdentifier: selected?.identifier,
                                nodeName: selected?.name,
                              }
                            : s,
                        ),
                      )
                    }}
                    className="flex-1 px-3 py-2 border border-slate-300 rounded-lg text-sm focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
                  >
                    <option value="">Select node…</option>
                    {writableNodes.map(nodeOption => (
                      <option key={nodeOption.identifier} value={nodeOption.identifier}>
                        {nodeOption.name}
                      </option>
                    ))}
                  </select>
                  <button
                    onClick={() => deleteScenario(scenario.id)}
                    className="p-2 text-slate-400 hover:text-red-600 hover:bg-red-100 rounded-lg transition-colors"
                  >
                    <XCircle className="w-4 h-4" />
                  </button>
                </div>
              </div>
            </div>
          )
        })}
      </div>

      {scenarios.length === 0 && (
        <div className="text-center py-12 text-slate-500">
          <AlertTriangle className="w-12 h-12 mx-auto mb-4 text-slate-300" />
          <h3 className="text-lg font-medium mb-2">No Fault Scenarios</h3>
          <p className="text-sm">Create fault scenarios to test system resilience and value overrides.</p>
        </div>
      )}
    </div>
  )
}

export default FaultInjection
