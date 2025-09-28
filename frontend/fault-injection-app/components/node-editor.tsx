"use client"

import React, { useCallback, useEffect, useMemo, useState } from "react"
import {
  AlertTriangle,
  CheckCircle2,
  LockKeyhole,
  PenSquare,
  RefreshCw,
  Save,
  Search,
  X,
} from "lucide-react"
import { API_BASE } from "@/lib/utils"

type AccessLevel = 0 | 1 | 2 | 3

type DataType =
  | "String"
  | "Double"
  | "Float"
  | "Real"
  | "Int"
  | "Int32"
  | "Integer"
  | "Long"
  | "Bool"
  | "Boolean"
  | "DateTime"
  | "Byte"
  | string

interface AmlItem {
  identifier: string
  name: string
  namespace?: string
  description?: string
  value: string
  dataType?: DataType
  access: AccessLevel
  timestamp?: string
  minValue?: number
  maxValue?: number
  step?: number
  pattern?: string
}

interface ApiItem extends AmlItem {
  timestamp?: string
}

type Feedback = { type: "success" | "error" | "info"; message: string } | null

const ACCESS_LABEL: Record<AccessLevel, string> = {
  0: "No Access",
  1: "Read Only",
  2: "Write Only",
  3: "Read / Write",
}

const hasWriteAccess = (item: AmlItem) => item.access === 2 || item.access === 3

const normaliseValue = (value: unknown): string => {
  if (value === null || value === undefined) return ""
  if (typeof value === "boolean") return value ? "true" : "false"
  if (typeof value === "number" && Number.isFinite(value)) return value.toString()
  if (value instanceof Date) return value.toISOString()
  if (typeof value === "string") {
    if (value === "True" || value === "False") return value.toLowerCase()
    return value
  }

  const text = String(value)
  if (text === "True" || text === "False") return text.toLowerCase()
  return text
}

const mapApiResponse = (raw: any): AmlItem => {
  const toNumber = (value: any) => {
    if (typeof value === "number") return Number.isFinite(value) ? value : undefined
    if (typeof value === "string" && value.trim().length > 0) {
      const parsed = Number.parseFloat(value.trim())
      return Number.isFinite(parsed) ? parsed : undefined
    }
    return undefined
  }

  return {
    identifier: raw.identifier ?? raw.Identifier ?? "",
    name: raw.name ?? raw.Name ?? raw.identifier ?? "Unnamed",
    namespace: raw.namespace ?? raw.namespaceUri ?? raw.Namespace ?? undefined,
    description: raw.description ?? raw.Description ?? undefined,
    value: normaliseValue(raw.value ?? raw.Value ?? ""),
    dataType: raw.dataType ?? raw.DataType ?? "String",
    access: (raw.access ?? raw.Access ?? 1) as AccessLevel,
    timestamp: raw.timestamp ?? raw.Timestamp ?? undefined,
    minValue: toNumber(raw.minValue ?? raw.MinValue),
    maxValue: toNumber(raw.maxValue ?? raw.MaxValue),
    step: toNumber(raw.step ?? raw.Step),
    pattern: raw.pattern ?? raw.Pattern ?? undefined,
  }
}

const NodeEditor: React.FC = () => {
    const [items, setItems] = useState<AmlItem[]>([])
    const [search, setSearch] = useState("")
    const [loading, setLoading] = useState(false)
    const [error, setError] = useState<string | null>(null)
    const [editBuffer, setEditBuffer] = useState<Record<string, string>>({})
    const [saving, setSaving] = useState<Record<string, boolean>>({})
    const [feedback, setFeedback] = useState<Feedback>(null)

    const loadItems = useCallback(async () => {
      setLoading(true)
      setError(null)
      try {
        const res = await fetch(`${API_BASE}/api/aml/items`)
        if (!res.ok) throw new Error(`Failed to load AML items (${res.status})`)
        const payload = await res.json()
        const parsed = (Array.isArray(payload) ? payload : [])
          .map(mapApiResponse)
          .filter((item) => item.identifier.length > 0)
        parsed.sort((a, b) => a.name.localeCompare(b.name))
        setItems(parsed)
      } catch (err) {
        console.error(err)
        setError(err instanceof Error ? err.message : "Unable to load AML repository")
      } finally {
        setLoading(false)
      }
    }, [])

    useEffect(() => {
      loadItems()
      const refetch = setInterval(loadItems, 15000)
      return () => clearInterval(refetch)
    }, [loadItems])

    useEffect(() => {
      if (!feedback) return
      const timer = setTimeout(() => setFeedback(null), 4000)
      return () => clearTimeout(timer)
    }, [feedback])

    const filteredItems = useMemo(() => {
      if (!search.trim()) return items
      const term = search.trim().toLowerCase()
      return items.filter((item) =>
        [item.name, item.identifier, item.namespace, item.dataType]
          .filter(Boolean)
          .some((field) => String(field).toLowerCase().includes(term)),
      )
    }, [items, search])

    const writableCount = useMemo(() => items.filter(hasWriteAccess).length, [items])

    const startEditing = (item: AmlItem) => {
      if (!hasWriteAccess(item)) return
      setEditBuffer((prev) => ({ ...prev, [item.identifier]: item.value ?? "" }))
    }

    const cancelEditing = (identifier: string) => {
      setEditBuffer((prev) => {
        const next = { ...prev }
        delete next[identifier]
        return next
      })
    }

    const updateBuffer = (identifier: string, value: string) => {
      setEditBuffer((prev) => ({ ...prev, [identifier]: value }))
    }

    const isEditing = (identifier: string) => identifier in editBuffer

    const inputConfig = (item: AmlItem) => {
      const typeHint = item.dataType?.toLowerCase() ?? "string"
      if (typeHint.includes("bool")) {
        return { mode: "boolean" as const }
      }
      if (typeHint.includes("int") || typeHint.includes("i32") || typeHint.includes("i64")) {
        return { mode: "number" as const, step: 1 }
      }
      if (typeHint.includes("double") || typeHint.includes("float") || typeHint.includes("real")) {
        return { mode: "number" as const, step: "any" }
      }
      return { mode: "text" as const }
    }

    const saveItem = async (item: AmlItem) => {
      const bufferValue = editBuffer[item.identifier]
      if (bufferValue === undefined) return

      setSaving((prev) => ({ ...prev, [item.identifier]: true }))
      try {
        const res = await fetch(`${API_BASE}/api/aml/items/${encodeURIComponent(item.identifier)}` , {
          method: "PUT",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ value: bufferValue, clientId: "node-editor" }),
        })

        if (!res.ok) {
          let reason = `${res.status} ${res.statusText}`
          try {
            const errPayload = await res.json()
            if (errPayload?.error) reason = errPayload.error
          } catch {
            // ignore json parse errors
          }
          throw new Error(`Failed to update ${item.name}: ${reason}`)
        }

        const updatedNode = await res.json()
        const updated = mapApiResponse(updatedNode)
        setItems((prev) => prev.map((entry) => (entry.identifier === updated.identifier ? updated : entry)))
        cancelEditing(item.identifier)
        setFeedback({ type: "success", message: `${updated.name} updated successfully.` })
      } catch (err) {
        console.error(err)
        setFeedback({
          type: "error",
          message: err instanceof Error ? err.message : `Failed to update ${item.name}`,
        })
      } finally {
        setSaving((prev) => {
          const next = { ...prev }
          delete next[item.identifier]
          return next
        })
      }
    }

    const renderFeedback = () => {
      if (!feedback) return null
      const Icon = feedback.type === "success" ? CheckCircle2 : feedback.type === "error" ? AlertTriangle : RefreshCw
      const bgClass =
        feedback.type === "success"
          ? "bg-green-50 border-green-200 text-green-700"
          : feedback.type === "error"
            ? "bg-red-50 border-red-200 text-red-700"
            : "bg-blue-50 border-blue-200 text-blue-700"

      return (
        <div className={`flex items-center gap-3 px-4 py-3 border rounded-lg ${bgClass}`}>
          <Icon className="w-5 h-5" />
          <p className="text-sm font-medium">{feedback.message}</p>
        </div>
      )
    }

    return (
      <div className="space-y-6">
        <div className="flex flex-col gap-4 md:flex-row md:items-center md:justify-between">
          <div>
            <h2 className="text-3xl font-bold text-slate-900">Node Editor</h2>
            <p className="text-slate-600">
              Update OPC UA values for tags you have permission to write. Changes persist back to the AML manifest and OPC UA server.
            </p>
          </div>
          <div className="flex items-center gap-3">
            <div className="hidden sm:flex items-center gap-2 rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm text-slate-600">
              <PenSquare className="w-4 h-4 text-blue-600" />
              <span>
                {writableCount} / {items.length} writable
              </span>
            </div>
            <button
              onClick={loadItems}
              className="flex items-center gap-2 rounded-lg border border-slate-200 bg-white px-4 py-2 text-sm font-medium text-slate-700 shadow-sm hover:bg-slate-100"
              disabled={loading}
            >
              <RefreshCw className={`w-4 h-4 ${loading ? "animate-spin" : "text-slate-500"}`} />
              Refresh
            </button>
          </div>
        </div>

        {renderFeedback()}

        {error && (
          <div className="flex items-center gap-3 rounded-lg border border-red-200 bg-red-50 px-4 py-3 text-red-700">
            <AlertTriangle className="w-5 h-5" />
            <p className="text-sm font-medium">{error}</p>
          </div>
        )}

        <div className="flex flex-col gap-4 rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
          <div className="flex flex-col gap-3 md:flex-row md:items-center md:justify-between">
            <div className="relative w-full md:max-w-sm">
              <Search className="absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
              <input
                value={search}
                onChange={(event) => setSearch(event.target.value)}
                placeholder="Search by name, identifier, namespace, data type..."
                className="w-full rounded-lg border border-slate-200 py-2 pl-10 pr-3 text-sm text-slate-700 shadow-sm placeholder:text-slate-400 focus:border-blue-400 focus:outline-none focus:ring-1 focus:ring-blue-400"
              />
            </div>

            <div className="flex items-center gap-2 text-xs text-slate-500">
              <div className="flex items-center gap-1">
                <PenSquare className="h-3.5 w-3.5 text-blue-500" />
                <span>Writable</span>
              </div>
              <div className="flex items-center gap-1">
                <LockKeyhole className="h-3.5 w-3.5 text-slate-400" />
                <span>Read Only</span>
              </div>
            </div>
          </div>

          <div className="overflow-hidden rounded-lg border border-slate-200">
            <div className="grid grid-cols-12 bg-slate-100 px-4 py-2 text-xs font-semibold uppercase tracking-wider text-slate-600">
              <div className="col-span-3">Name</div>
              <div className="col-span-2">Identifier</div>
              <div className="col-span-2">Namespace</div>
              <div className="col-span-1">Data Type</div>
              <div className="col-span-2">Value</div>
              <div className="col-span-1">Access</div>
              <div className="col-span-1 text-right">Action</div>
            </div>

            <div className="divide-y divide-slate-200">
              {loading && items.length === 0 ? (
                <div className="px-4 py-6 text-center text-sm text-slate-500">Loading AML items…</div>
              ) : filteredItems.length === 0 ? (
                <div className="px-4 py-6 text-center text-sm text-slate-500">No nodes match your search.</div>
              ) : (
                filteredItems.map((item) => {
                  const writable = hasWriteAccess(item)
                  const editing = isEditing(item.identifier)
                  const bufferValue = editBuffer[item.identifier]
                  const config = inputConfig(item)
                  return (
                    <div
                      key={item.identifier}
                      className={`grid grid-cols-12 items-center px-4 py-3 text-sm transition-colors ${
                        editing ? "bg-blue-50" : "bg-white hover:bg-slate-50"
                      }`}
                    >
                      <div className="col-span-3 flex flex-col">
                        <span className="font-medium text-slate-900">{item.name}</span>
                        {item.description && <span className="text-xs text-slate-500">{item.description}</span>}
                      </div>
                      <div className="col-span-2 text-slate-600">{item.identifier}</div>
                      <div className="col-span-2 text-slate-600">{item.namespace ?? "—"}</div>
                      <div className="col-span-1 text-slate-600">{item.dataType ?? "String"}</div>
                      <div className="col-span-2">
                        {editing ? (
                          config.mode === "boolean" ? (
                            <select
                              value={bufferValue}
                              onChange={(event) => updateBuffer(item.identifier, event.target.value)}
                              className="w-full rounded-lg border border-slate-300 bg-white px-3 py-1 text-sm text-slate-700 focus:border-blue-400 focus:outline-none focus:ring-1 focus:ring-blue-400"
                            >
                              <option value="true">true</option>
                              <option value="false">false</option>
                            </select>
                          ) : (
                            <input
                              type={config.mode === "number" ? "number" : "text"}
                              step={config.mode === "number" ? config.step : undefined}
                              value={bufferValue ?? ""}
                              onChange={(event) => updateBuffer(item.identifier, event.target.value)}
                              className="w-full rounded-lg border border-slate-300 px-3 py-1 text-sm text-slate-700 focus:border-blue-400 focus:outline-none focus:ring-1 focus:ring-blue-400"
                            />
                          )
                        ) : (
                          <span className="font-mono text-slate-800">{item.value ?? ""}</span>
                        )}
                      </div>
                      <div className="col-span-1">
                        <span className={`inline-flex items-center gap-1 text-xs font-medium ${writable ? "text-blue-600" : "text-slate-400"}`}>
                          {writable ? <PenSquare className="h-3.5 w-3.5" /> : <LockKeyhole className="h-3.5 w-3.5" />}
                          {ACCESS_LABEL[item.access]}
                        </span>
                      </div>
                      <div className="col-span-1 flex justify-end">
                        {editing ? (
                          <div className="flex items-center gap-2">
                            <button
                              onClick={() => saveItem(item)}
                              disabled={saving[item.identifier]}
                              className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-3 py-1 text-xs font-medium text-white shadow-sm hover:bg-blue-700 disabled:cursor-not-allowed disabled:opacity-60"
                            >
                              <Save className={`h-3.5 w-3.5 ${saving[item.identifier] ? "animate-pulse" : ""}`} />
                              Save
                            </button>
                            <button
                              onClick={() => cancelEditing(item.identifier)}
                              className="inline-flex items-center gap-1 rounded-lg border border-slate-300 px-3 py-1 text-xs font-medium text-slate-600 hover:bg-slate-100"
                            >
                              <X className="h-3.5 w-3.5" />
                              Cancel
                            </button>
                          </div>
                        ) : (
                          <button
                            onClick={() => startEditing(item)}
                            disabled={!writable}
                            className={`inline-flex items-center gap-1 rounded-lg px-3 py-1 text-xs font-medium shadow-sm transition-colors ${
                              writable
                                ? "border border-blue-200 bg-blue-50 text-blue-700 hover:bg-blue-100"
                                : "border border-slate-200 bg-slate-100 text-slate-400 cursor-not-allowed"
                            }`}
                          >
                            <PenSquare className="h-3.5 w-3.5" />
                            Edit
                          </button>
                        )}
                      </div>
                    </div>
                  )
                })
              )}
            </div>
          </div>
        </div>
      </div>
    )
}

export default NodeEditor
