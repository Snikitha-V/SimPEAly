"use client"

import type React from "react"
import { useState, useEffect, useCallback, useMemo } from "react"
import { HubConnectionBuilder, HubConnection, LogLevel } from "@microsoft/signalr"
import {
  ChevronRight,
  ChevronDown,
  Server,
  Database,
  Settings,
  Activity,
  Eye,
  CreditCard as Edit3,
  RefreshCw,
} from "lucide-react"

const ROOT_NODE_ID = "root::MTPItems"

interface OPCUANode {
  nodeId: string
  displayName: string
  nodeClass: "Object" | "Variable" | "Method" | "ObjectType" | "VariableType"
  dataType?: string
  value?: any
  accessLevel?: "Read" | "Write" | "ReadWrite"
  children?: OPCUANode[]
}

interface RawOPCUANode {
  nodeId: string
  identifier?: string
  displayName: string
  nodeClass: string
  dataType?: string
  value?: unknown
  accessLevel?: "Read" | "Write" | "ReadWrite"
  namespaceUri?: string
}

interface OPCUANodesProps {
  serverRunning: boolean
}

const OPCUANodes: React.FC<OPCUANodesProps> = ({ serverRunning }) => {
  const apiBaseUrl = (process.env.NEXT_PUBLIC_API_BASE_URL ?? "http://localhost:5000").replace(/\/$/, "")
  const [rawNodes, setRawNodes] = useState<RawOPCUANode[]>([])
  const [expandedNodes, setExpandedNodes] = useState<Set<string>>(new Set())
  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(null)
  const [editingNodeId, setEditingNodeId] = useState<string | null>(null)
  const [editValue, setEditValue] = useState<string>("")
  const [isLoading, setIsLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [isSaving, setIsSaving] = useState<string | null>(null)
  const [connection, setConnection] = useState<HubConnection | null>(null)
  const [connectionStatus, setConnectionStatus] = useState<"connecting" | "connected" | "reconnecting" | "disconnected">("connecting")
  const [lastUpdateTs, setLastUpdateTs] = useState<Date | null>(null)

  const namespaceId = useCallback((ns?: string) => `namespace:${(ns?.trim() && ns.trim().length > 0 ? ns.trim() : "Default")}`, [])

  const normalizeDataType = useCallback((dataType?: string) => {
    if (!dataType) return undefined
    const trimmed = dataType.trim()
    const lower = trimmed.toLowerCase()
    switch (lower) {
      case "double":
      case "float":
      case "real":
        return "Double"
      case "int":
      case "int32":
      case "integer":
        return "Integer"
      case "bool":
      case "boolean":
        return "Boolean"
      case "datetime":
        return "DateTime"
      default:
        return trimmed
    }
  }, [])

  const buildNodeTree = useCallback(
    (nodes: RawOPCUANode[]): OPCUANode[] => {
      if (nodes.length === 0) return []

      const namespaceMap = new Map<string, OPCUANode>()
      const root: OPCUANode = {
        nodeId: ROOT_NODE_ID,
        displayName: "MTP Items",
        nodeClass: "Object",
        children: [],
      }

      nodes
        .sort((a, b) => a.displayName.localeCompare(b.displayName))
        .forEach((node) => {
          const nsLabel = node.namespaceUri?.trim() && node.namespaceUri.trim().length > 0 ? node.namespaceUri.trim() : "Default"
          const nsNodeId = namespaceId(node.namespaceUri)

          let nsNode = namespaceMap.get(nsNodeId)
          if (!nsNode) {
            nsNode = {
              nodeId: nsNodeId,
              displayName: nsLabel,
              nodeClass: "Object",
              children: [],
            }
            namespaceMap.set(nsNodeId, nsNode)
            root.children?.push(nsNode)
          }

          nsNode.children?.push({
            nodeId: node.nodeId,
            displayName: node.displayName,
            nodeClass: "Variable",
            dataType: normalizeDataType(node.dataType),
            value: node.value,
            accessLevel: node.accessLevel,
          })
        })

      root.children?.forEach((nsNode) => {
        nsNode.children = nsNode.children?.sort((a, b) => a.displayName.localeCompare(b.displayName))
      })

      return root.children && root.children.length > 0 ? [root] : []
    },
    [namespaceId, normalizeDataType],
  )

  const treeNodes = useMemo(() => buildNodeTree(rawNodes), [buildNodeTree, rawNodes])

  const rawNodeMap = useMemo(() => {
    const map = new Map<string, RawOPCUANode>()
    rawNodes.forEach((node) => {
      map.set(node.nodeId, node)
    })
    return map
  }, [rawNodes])

  const findNodeById = useCallback((nodes: OPCUANode[], nodeId: string | null): OPCUANode | null => {
    if (!nodeId) return null
    const stack = [...nodes]
    while (stack.length > 0) {
      const current = stack.pop()
      if (!current) continue
      if (current.nodeId === nodeId) return current
      if (current.children) stack.push(...current.children)
    }
    return null
  }, [])

  const selectedNode = useMemo(() => findNodeById(treeNodes, selectedNodeId), [findNodeById, selectedNodeId, treeNodes])
  const selectedRawNode = useMemo(() => (selectedNodeId ? rawNodes.find((node) => node.nodeId === selectedNodeId) : undefined), [rawNodes, selectedNodeId])

  const toDisplayName = useCallback((display: unknown, fallback: string) => {
    if (display == null) return fallback
    if (typeof display === "string") return display
    if (typeof display === "object" && "text" in (display as Record<string, unknown>)) {
      const text = (display as Record<string, unknown>).text
      if (typeof text === "string" && text.length > 0) return text
    }
    if (typeof display === "object" && "Text" in (display as Record<string, unknown>)) {
      const text = (display as Record<string, unknown>).Text
      if (typeof text === "string" && text.length > 0) return text
    }
    return fallback
  }, [])

  const normalizeAccessLevel = useCallback((access: unknown): "Read" | "Write" | "ReadWrite" | undefined => {
    if (typeof access !== "string") return undefined
    const normalized = access.trim()
    if (normalized === "Read" || normalized === "Write" || normalized === "ReadWrite") {
      return normalized
    }
    return undefined
  }, [])

  const fetchNodes = useCallback(async () => {
    // Fetch regardless of serverRunning so AML parsed items always appear
    setIsLoading(true)
    try {
      const response = await fetch(`${apiBaseUrl}/api/opcua/nodes`)
      if (!response.ok) {
        throw new Error(`Request failed with status ${response.status}`)
      }

      const payload = await response.json()
      if (!Array.isArray(payload)) {
        throw new Error("Unexpected response shape")
      }

      const normalized: RawOPCUANode[] = payload
        .map((item: any) => ({
          nodeId: item?.nodeId ? String(item.nodeId) : "",
          identifier: item?.identifier ? String(item.identifier) : undefined,
          displayName: toDisplayName(item?.displayName, item?.identifier ?? item?.nodeId ?? "Unnamed"),
          nodeClass: typeof item?.nodeClass === "string" ? item.nodeClass : "Variable",
          dataType: item?.dataType ? String(item.dataType) : undefined,
          value: item?.value ?? null,
          accessLevel: normalizeAccessLevel(item?.accessLevel) ?? "Read",
          namespaceUri: item?.namespaceUri ? String(item.namespaceUri) : undefined,
        }))
        .filter((node: RawOPCUANode) => node.nodeId.length > 0)

      setRawNodes(normalized)
      setError(null)

      setExpandedNodes((prev) => {
        if (normalized.length === 0) return new Set<string>()

        const next = new Set(prev)
        next.add(ROOT_NODE_ID)
        const namespaceIds = new Set<string>()
        normalized.forEach((node) => namespaceIds.add(namespaceId(node.namespaceUri)))
        namespaceIds.forEach((id) => next.add(id))
        return next
      })
    } catch (err) {
      console.error(err)
      setRawNodes([])
      setExpandedNodes(new Set())
      setError(err instanceof Error ? err.message : "Failed to load OPC UA nodes")
    } finally {
      setIsLoading(false)
    }
  }, [apiBaseUrl, namespaceId, normalizeAccessLevel, toDisplayName])

  useEffect(() => {
    fetchNodes()
    // Short polling as a safety net before SignalR connects or if it drops
    let pollInterval: any = setInterval(() => fetchNodes(), 15000)

    let active = true
    const establishConnection = async () => {
      try {
        setConnectionStatus("connecting")
        const hub = new HubConnectionBuilder()
          .withUrl(`${apiBaseUrl}/simulationHub`)
          .withAutomaticReconnect()
          .configureLogging(LogLevel.Warning)
          .build()

        hub.onreconnecting(() => setConnectionStatus("reconnecting"))
        hub.onreconnected(() => setConnectionStatus("connected"))
        hub.onclose(() => {
          setConnectionStatus("disconnected")
          // Ensure polling resumes more aggressively when disconnected
          if (!pollInterval) pollInterval = setInterval(() => fetchNodes(), 15000)
        })

        hub.on("ReceiveUpdate", (update: any) => {
          // Expected shape: { nodeId?, identifier?, value, timestamp? }
          if (!update) return
            
          const { nodeId, identifier, value } = update
          // Attempt to find a matching nodeId or identifier
          setRawNodes(prev => {
            let found = false
            const next = prev.map(n => {
              if (n.nodeId === nodeId || (identifier && n.identifier === identifier)) {
                found = true
                return { ...n, value }
              }
              return n
            })
            if (!found) {
              // Unknown node -> refresh full list once (non-blocking)
              fetchNodes()
            }
            return next
          })
          setLastUpdateTs(new Date())
        })

        await hub.start()
        if (!active) return
        setConnection(hub)
        setConnectionStatus("connected")
        // Subscribe to all updates (backend supports SubscribeAll)
        try { await hub.invoke("SubscribeAll") } catch { /* ignore if method absent */ }
        // Once real-time established, relax polling to reduce load
        if (pollInterval) {
          clearInterval(pollInterval)
          pollInterval = setInterval(() => fetchNodes(), 60000)
        }
      } catch (err) {
        console.warn("SignalR connection failed; will rely on polling", err)
        setConnectionStatus("disconnected")
      }
    }

    establishConnection()

    return () => {
      active = false
      if (pollInterval) clearInterval(pollInterval)
      if (connection) {
        connection.stop().catch(() => {})
      }
    }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [fetchNodes, apiBaseUrl])

  const toggleNode = (nodeId: string) => {
    setExpandedNodes((prev) => {
      const newSet = new Set(prev)
      if (newSet.has(nodeId)) {
        newSet.delete(nodeId)
      } else {
        newSet.add(nodeId)
      }
      return newSet
    })
  }

  const selectNode = (nodeId: string) => {
    setSelectedNodeId((current) => (current === nodeId ? null : nodeId))
  }

  const startEditing = (nodeId: string, currentValue: any) => {
    setEditingNodeId(nodeId)
    setEditValue(currentValue != null ? String(currentValue) : "")
  }

  const updateLocalNodeValue = useCallback(
    (nodeId: string, newValue: string) => {
      setRawNodes((prev) =>
        prev.map((node) =>
          node.nodeId === nodeId
            ? {
                ...node,
                value: convertValue(newValue, node.dataType),
              }
            : node,
        ),
      )
    },
    [],
  )

  // Persist value to backend (placed after updateLocalNodeValue so dependency is defined)
  const persistNodeValue = useCallback(
    async (nodeId: string, newValue: string, dataType?: string) => {
      const raw = rawNodeMap.get(nodeId)
      if (!raw) return
      const identifier = raw.identifier || raw.nodeId
      setIsSaving(nodeId)
      try {
        const converted = convertValue(newValue, dataType)
        const res = await fetch(`${apiBaseUrl}/api/aml/items/${encodeURIComponent(identifier)}`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ value: String(converted), clientId: 'web-ui' })
        })
        if (!res.ok) throw new Error(`Write failed (${res.status})`)
        const updated = await res.json()
        updateLocalNodeValue(nodeId, updated.value ?? updated.Value ?? String(converted))
      } catch (e) {
        console.error(e)
        setError(e instanceof Error ? e.message : 'Failed to write value')
      } finally {
        setIsSaving(null)
      }
    },
    [apiBaseUrl, rawNodeMap, updateLocalNodeValue],
  )

  const saveEdit = () => {
    if (editingNodeId) {
      const raw = rawNodeMap.get(editingNodeId)
      const dt = raw?.dataType
      const valueToSave = editValue
      // Optimistic local update
      updateLocalNodeValue(editingNodeId, valueToSave)
      persistNodeValue(editingNodeId, valueToSave, dt)
      setEditingNodeId(null)
      setEditValue("")
    }
  }

  const cancelEdit = () => {
    setEditingNodeId(null)
    setEditValue("")
  }

  const convertValue = (value: string, dataType?: string) => {
    const normalized = dataType?.toLowerCase()
    switch (normalized) {
      case "double":
      case "float":
      case "real": {
        const parsed = Number.parseFloat(value)
        return Number.isNaN(parsed) ? value : parsed
      }
      case "int":
      case "int32":
      case "integer": {
        const parsed = Number.parseInt(value, 10)
        return Number.isNaN(parsed) ? value : parsed
      }
      case "bool":
      case "boolean":
        return value.trim().toLowerCase() === "true" || value.trim() === "1"
      default:
        return value
    }
  }

  const getNodeIcon = (nodeClass: string) => {
    switch (nodeClass) {
      case "Object":
        return <Server className="w-4 h-4 text-blue-600" />
      case "Variable":
        return <Database className="w-4 h-4 text-green-600" />
      case "Method":
        return <Settings className="w-4 h-4 text-purple-600" />
      default:
        return <Activity className="w-4 h-4 text-slate-400" />
    }
  }

  const formatValue = (value: unknown) => {
    if (value === null) return "null"
    if (value === undefined) return "" 
    if (typeof value === "object") {
      try {
        return JSON.stringify(value)
      } catch {
        return String(value)
      }
    }
    return String(value)
  }

  const renderNode = (node: OPCUANode, level = 0) => {
    const hasChildren = node.children && node.children.length > 0
    const isExpanded = expandedNodes.has(node.nodeId)
    const isSelected = selectedNodeId === node.nodeId
    const isEditing = editingNodeId === node.nodeId
    const rawNode = rawNodeMap.get(node.nodeId)
    const canWrite = rawNode?.accessLevel === "Write" || rawNode?.accessLevel === "ReadWrite"
    const nodeValue = rawNode?.value ?? node.value
    const dataType = rawNode?.dataType ?? node.dataType

    return (
      <div key={node.nodeId}>
        <div
          className={`flex items-center space-x-2 p-2 rounded-lg cursor-pointer hover:bg-slate-50 ${
            isSelected ? "bg-blue-50 border border-blue-200" : ""
          }`}
          style={{ marginLeft: level * 20 }}
          onClick={() => selectNode(node.nodeId)}
        >
          <div className="flex items-center space-x-1">
            {hasChildren ? (
              <button
                onClick={(e) => {
                  e.stopPropagation()
                  toggleNode(node.nodeId)
                }}
                className="p-1 hover:bg-slate-200 rounded"
              >
                {isExpanded ? (
                  <ChevronDown className="w-4 h-4 text-slate-600" />
                ) : (
                  <ChevronRight className="w-4 h-4 text-slate-600" />
                )}
              </button>
            ) : (
              <div className="w-6" />
            )}
            {getNodeIcon(node.nodeClass)}
          </div>

          <div className="flex-1 min-w-0">
            <div className="flex items-center justify-between">
              <span className="text-sm font-medium text-slate-900 truncate">{node.displayName}</span>
              {node.nodeClass === "Variable" && (
                <div className="flex items-center space-x-2">
                  {isEditing ? (
                    <div className="flex items-center space-x-1">
                      <input
                        type="text"
                        value={editValue}
                        onChange={(e) => setEditValue(e.target.value)}
                        className="w-20 px-2 py-1 text-xs border border-slate-300 rounded"
                        onKeyDown={(e) => {
                          if (e.key === "Enter") saveEdit()
                          if (e.key === "Escape") cancelEdit()
                        }}
                        onClick={(e) => e.stopPropagation()}
                        autoFocus
                      />
                      <button
                        onClick={(e) => {
                          e.stopPropagation()
                          saveEdit()
                        }}
                        className="p-1 text-green-600 hover:bg-green-100 rounded"
                      >
                        <Eye className="w-3 h-3" />
                      </button>
                    </div>
                  ) : (
                    <div className="flex items-center space-x-1">
                      <span
                        className={`text-xs font-mono px-2 py-1 rounded ${
                          isSaving === node.nodeId ? 'bg-yellow-100 text-yellow-800' : 'bg-green-100 text-green-800'
                        }`}
                      >
                        {isSaving === node.nodeId ? 'Saving…' : formatValue(nodeValue)}
                      </span>
                      {canWrite && (
                        <button
                          onClick={(e) => {
                            e.stopPropagation()
                            startEditing(node.nodeId, nodeValue)
                          }}
                          className="p-1 text-slate-400 hover:text-blue-600 hover:bg-blue-100 rounded"
                        >
                          <Edit3 className="w-3 h-3" />
                        </button>
                      )}
                    </div>
                  )}
                </div>
              )}
            </div>
            {isSelected && (
              <div className="text-xs text-slate-500 mt-1">
                {node.nodeId} | {node.nodeClass}
                {dataType && ` | ${normalizeDataType(dataType)}`}
                {rawNode?.accessLevel && ` | ${rawNode.accessLevel}`}
              </div>
            )}
          </div>
        </div>

        {hasChildren && isExpanded && node.children && (
          <div>{node.children.map((child) => renderNode(child, level + 1))}</div>
        )}
      </div>
    )
  }

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex items-center justify-between">
        <h2 className="text-3xl font-bold text-slate-900">OPC UA Address Space</h2>
        <div className="flex items-center space-x-4">
          <div className={`flex items-center space-x-2 px-3 py-2 rounded-lg ${rawNodes.length > 0 ? 'bg-green-100 text-green-700' : 'bg-slate-100 text-slate-500'}`}>
            <Activity className="w-4 h-4" />
            <span className="text-sm font-medium">{rawNodes.length > 0 ? 'Parsed AML' : 'No Nodes'}</span>
          </div>
          <div className={`flex items-center space-x-2 px-3 py-2 rounded-lg text-xs ${
              connectionStatus === 'connected' ? 'bg-emerald-100 text-emerald-700' :
              connectionStatus === 'reconnecting' ? 'bg-yellow-100 text-yellow-700' :
              connectionStatus === 'connecting' ? 'bg-blue-100 text-blue-700' :
              'bg-red-100 text-red-700'
            }`}>
            <span>{connectionStatus}</span>
            {lastUpdateTs && <span className="opacity-70">{lastUpdateTs.toLocaleTimeString()}</span>}
          </div>
          <button
            onClick={fetchNodes}
            disabled={isLoading}
            className={`flex items-center space-x-2 px-4 py-2 rounded-lg transition-colors text-white ${
              isLoading ? 'bg-blue-400 cursor-not-allowed' : 'bg-blue-600 hover:bg-blue-700'
            }`}
          >
            <RefreshCw className="w-4 h-4" />
            <span>{isLoading ? 'Refreshing' : 'Refresh'}</span>
          </button>
        </div>
      </div>

      <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
        <div className="flex items-center justify-between mb-4">
          <h3 className="text-lg font-semibold text-slate-900">Node Tree</h3>
          <div className="text-sm text-slate-500">
            {rawNodes.length > 0 ? `${rawNodes.length} nodes loaded` : "No nodes available"}
          </div>
        </div>

        {error && (
          <div className="mb-4 rounded-lg border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-700">
            {error}
          </div>
        )}

        {treeNodes.length === 0 && !isLoading && (
          <div className="text-center py-8 text-slate-500">
            <Database className="w-12 h-12 mx-auto mb-4 text-slate-300" />
            <p className="text-lg font-medium mb-2">No MTP Nodes Loaded</p>
            <p className="text-sm">Upload an MTP (AML) file to populate the address space.</p>
            {!serverRunning && (
              <p className="text-xs mt-2 text-slate-400">Server not running, but nodes will still display once parsed.</p>
            )}
          </div>
        )}

        {treeNodes.length > 0 && (
          <div className="space-y-1 max-h-96 overflow-y-auto">{treeNodes.map((node) => renderNode(node))}</div>
        )}
      </div>

      {/* Node Details Panel */}
      {selectedNode && (
        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <h3 className="text-lg font-semibold text-slate-900 mb-4">Node Details</h3>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-6">
            <div>
              <h4 className="text-sm font-medium text-slate-700 mb-2">Properties</h4>
              <div className="space-y-2 text-sm">
                <div className="flex justify-between">
                  <span className="text-slate-600">Node ID:</span>
                  <span className="font-mono text-xs">{selectedNode.nodeId}</span>
                </div>
                <div className="flex justify-between">
                  <span className="text-slate-600">Node Class:</span>
                  <span className="font-medium">{selectedNode.nodeClass}</span>
                </div>
                <div className="flex justify-between">
                  <span className="text-slate-600">Data Type:</span>
                  <span className="font-medium">{normalizeDataType(selectedRawNode?.dataType) ?? "-"}</span>
                </div>
                <div className="flex justify-between">
                  <span className="text-slate-600">Access Level:</span>
                  <span className="font-medium">{selectedRawNode?.accessLevel ?? "-"}</span>
                </div>
                {selectedRawNode?.namespaceUri && (
                  <div className="flex justify-between">
                    <span className="text-slate-600">Namespace:</span>
                    <span className="font-medium">{selectedRawNode.namespaceUri}</span>
                  </div>
                )}
              </div>
            </div>
            <div>
              <h4 className="text-sm font-medium text-slate-700 mb-2">Current Value</h4>
              <div className="p-4 bg-slate-50 rounded-lg">
                <div className="text-2xl font-bold text-slate-900">
                  {selectedRawNode ? formatValue(selectedRawNode.value) : "-"}
                </div>
                <div className="text-sm text-slate-500">{normalizeDataType(selectedRawNode?.dataType) ?? ""}</div>
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default OPCUANodes
