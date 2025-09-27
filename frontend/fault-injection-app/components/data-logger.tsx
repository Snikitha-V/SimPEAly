"use client"

import React, { useState, useEffect, useMemo } from "react"
import * as signalR from "@microsoft/signalr"
import { API_BASE } from "@/lib/utils"
import { Database, Search, Download, Filter, Calendar, Clock, Activity, AlertCircle, ChevronUp, ChevronDown, ArrowUpDown } from "lucide-react"

type ChangeKind = "read" | "write" | "subscription"
type QualityKind = "Good" | "Bad" | "Uncertain"

interface LogEntry {
  id: string
  timestamp: Date
  identifier: string
  name: string
  namespace: string
  dataType: string
  value: string
  previousValue?: string
  changeType: ChangeKind
  clientId?: string
  quality: QualityKind
}

type SortKey = "timestamp" | "name" | "value" | "changeType" | "clientId" | "quality"
type SortDirection = "asc" | "desc"
type DateRangeFilter = "all" | "1h" | "24h" | "7d" | "30d"

const DATE_RANGE_TO_MS: Record<DateRangeFilter, number | null> = {
  all: null,
  "1h": 60 * 60 * 1000,
  "24h": 24 * 60 * 60 * 1000,
  "7d": 7 * 24 * 60 * 60 * 1000,
  "30d": 30 * 24 * 60 * 60 * 1000,
}

const normaliseChangeType = (value: any): ChangeKind => {
  const normalised = String(value ?? "subscription").toLowerCase()
  if (normalised === "read" || normalised === "write" || normalised === "subscription") {
    return normalised
  }
  return "subscription"
}

const normaliseQuality = (value: any): QualityKind => {
  const normalised = String(value ?? "Good").toLowerCase()
  switch (normalised) {
    case "bad":
      return "Bad"
    case "uncertain":
      return "Uncertain"
    default:
      return "Good"
  }
}

const normaliseLogEntry = (row: any): LogEntry => {
  const timestampRaw = row.timestamp ?? row.Timestamp ?? Date.now()
  const identifier = row.identifier ?? row.Identifier ?? row.nodeId ?? row.NodeId ?? ""
  const name = row.name ?? row.Name ?? row.nodeName ?? row.NodeName ?? identifier
  const namespace = row.namespace ?? row.Namespace ?? ""
  const dataType = row.dataType ?? row.DataType ?? "String"
  const value = String(row.value ?? row.Value ?? "")
  const previousValueRaw = row.previousValue ?? row.PreviousValue
  const changeType = normaliseChangeType(row.changeType ?? row.ChangeType)
  const clientId = row.clientId ?? row.ClientId ?? undefined
  const quality = normaliseQuality(row.quality ?? row.Quality)

  return {
    id: String(row.id ?? row.Id ?? `${identifier}-${timestampRaw}`),
    timestamp: new Date(timestampRaw),
    identifier,
    name,
    namespace,
    dataType,
    value,
    previousValue: previousValueRaw != null ? String(previousValueRaw) : undefined,
    changeType,
    clientId,
    quality,
  }
}

const DataLogger: React.FC = () => {
  const [logs, setLogs] = useState<LogEntry[]>([])
  const [searchTerm, setSearchTerm] = useState("")
  const [filterType, setFilterType] = useState<"all" | "read" | "write" | "subscription">("all")
  const [filterQuality, setFilterQuality] = useState<"all" | "Good" | "Bad" | "Uncertain">("all")
  const [filterDateRange, setFilterDateRange] = useState<DateRangeFilter>("all")
  const [currentPage, setCurrentPage] = useState(1)
  const [sortKey, setSortKey] = useState<SortKey>("timestamp")
  const [sortDirection, setSortDirection] = useState<SortDirection>("desc")
  const itemsPerPage = 20

  // Fetch historical logs
  useEffect(() => {
    const fetchLogs = async () => {
      try {
        const res = await fetch(`${API_BASE}/api/logs`)
        const data = await res.json()
        const mapped: LogEntry[] = (data || []).map(normaliseLogEntry)
        setLogs(mapped)
      } catch (e) {
        console.error("Failed to fetch logs:", e)
      }
    }
    fetchLogs()
  }, [])

  // Setup SignalR connection
  useEffect(() => {
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`${API_BASE}/hubs/simulation`)
      .withAutomaticReconnect()
      .build()

    connection.on("ReceiveUpdate", (row: any) => {
      const log = normaliseLogEntry(row)
      setLogs(prev => [log, ...prev].slice(0, 1000)) // keep max 1000
    })

    connection.start().catch(console.error)
    return () => { connection.stop() }
  }, [])

  // Filtered logs
  const filteredLogs = useMemo(() => {
    const term = searchTerm.trim().toLowerCase()
    const windowMs = DATE_RANGE_TO_MS[filterDateRange]
    const now = Date.now()
    const result = logs.filter(log => {
      const matchesSearch =
        term.length === 0 ||
        log.name.toLowerCase().includes(term) ||
        log.identifier.toLowerCase().includes(term) ||
        log.namespace.toLowerCase().includes(term) ||
        (log.clientId ?? "").toLowerCase().includes(term)

      const matchesType = filterType === "all" || log.changeType === filterType
      const matchesQuality = filterQuality === "all" || log.quality === filterQuality
      const timestampMs = log.timestamp.getTime()
      const matchesDate =
        windowMs === null ||
        (!Number.isNaN(timestampMs) && now - timestampMs <= windowMs)

      return matchesSearch && matchesType && matchesQuality && matchesDate
    })

    const compare = (a: LogEntry, b: LogEntry) => {
      const multiplier = sortDirection === "asc" ? 1 : -1
      switch (sortKey) {
        case "timestamp":
          return (a.timestamp.getTime() - b.timestamp.getTime()) * multiplier
        case "name":
          return a.name.localeCompare(b.name) * multiplier
        case "value":
          return a.value.localeCompare(b.value, undefined, { numeric: true }) * multiplier
        case "changeType":
          return a.changeType.localeCompare(b.changeType) * multiplier
        case "clientId":
          return (a.clientId ?? "").localeCompare(b.clientId ?? "") * multiplier
        case "quality":
          return a.quality.localeCompare(b.quality) * multiplier
        default:
          return 0
      }
    }

    return result.slice().sort(compare)
  }, [logs, searchTerm, filterType, filterQuality, filterDateRange, sortKey, sortDirection])

  const handleSort = (key: SortKey) => {
    setSortKey(prevKey => {
      if (prevKey === key) {
        setSortDirection(prevDir => (prevDir === "asc" ? "desc" : "asc"))
        return prevKey
      }
      setSortDirection(key === "timestamp" ? "desc" : "asc")
      return key
    })
  }

  useEffect(() => {
    setCurrentPage(1)
  }, [searchTerm, filterType, filterQuality, filterDateRange, sortKey, sortDirection])

  const totalPages = Math.ceil(filteredLogs.length / itemsPerPage)
  const paginatedLogs = filteredLogs.slice((currentPage - 1) * itemsPerPage, currentPage * itemsPerPage)

  const exportLogs = () => {
    const csv = [
      "Timestamp,Node Name,Node ID,Value,Previous Value,Change Type,Client ID,Quality",
      ...filteredLogs.map(
        log =>
          `${log.timestamp.toISOString()},${log.name},${log.identifier},${log.value},${log.previousValue ?? ""},${log.changeType},${log.clientId ?? ""},${log.quality}`
      ),
    ].join("\n")

    const blob = new Blob([csv], { type: "text/csv" })
    const url = URL.createObjectURL(blob)
    const a = document.createElement("a")
    a.href = url
    a.download = `opcua_logs_${new Date().toISOString().split("T")[0]}.csv`
    document.body.appendChild(a)
    a.click()
    document.body.removeChild(a)
    URL.revokeObjectURL(url)
  }

  const getChangeTypeIcon = (type: string) => {
    switch (type) {
      case "read": return <Activity className="w-4 h-4 text-blue-600" />
      case "write": return <Database className="w-4 h-4 text-green-600" />
      case "subscription": return <Clock className="w-4 h-4 text-purple-600" />
      default: return <Activity className="w-4 h-4 text-slate-400" />
    }
  }

  const getQualityIndicator = (quality: string) => {
    switch (quality) {
      case "Good": return <div className="w-2 h-2 bg-green-500 rounded-full" />
      case "Bad": return <div className="w-2 h-2 bg-red-500 rounded-full" />
      case "Uncertain": return <div className="w-2 h-2 bg-yellow-500 rounded-full" />
      default: return <div className="w-2 h-2 bg-slate-300 rounded-full" />
    }
  }

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex items-center justify-between">
        <h2 className="text-3xl font-bold text-slate-900">Data Logger</h2>
        <div className="flex items-center space-x-4">
          <div className="text-sm text-slate-500">{filteredLogs.length} entries</div>
          <button
            onClick={exportLogs}
            className="flex items-center space-x-2 px-4 py-2 bg-green-600 text-white rounded-lg hover:bg-green-700 transition-colors"
          >
            <Download className="w-4 h-4" />
            <span>Export CSV</span>
          </button>
        </div>
      </div>

      {/* Filters */}
      <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
        <div className="grid grid-cols-1 md:grid-cols-4 gap-4">
          <FilterInput label="Search" value={searchTerm} onChange={setSearchTerm} Icon={Search} placeholder="Search nodes, IDs, clients..." />
          <FilterSelect label="Change Type" value={filterType} onChange={setFilterType} Icon={Filter} options={["all", "read", "write", "subscription"]} />
          <FilterSelect label="Quality" value={filterQuality} onChange={setFilterQuality} Icon={AlertCircle} options={["all", "Good", "Bad", "Uncertain"]} />
          <FilterSelect label="Date Range" value={filterDateRange} onChange={setFilterDateRange} Icon={Calendar} options={["all", "1h", "24h", "7d", "30d"]} />
        </div>
      </div>

      {/* Log Table */}
      <LogTable
        logs={paginatedLogs}
        getChangeTypeIcon={getChangeTypeIcon}
        getQualityIndicator={getQualityIndicator}
        onSort={handleSort}
        sortKey={sortKey}
        sortDirection={sortDirection}
      />
      {totalPages > 1 && <Pagination currentPage={currentPage} totalPages={totalPages} setCurrentPage={setCurrentPage} itemsPerPage={itemsPerPage} filteredLogs={filteredLogs} />}
    </div>
  )
}

export default DataLogger

// --- Subcomponents for cleaner code ---
const FilterInput: React.FC<{label:string,value:string,onChange:(v:string)=>void,Icon:any,placeholder?:string}> = ({label,value,onChange,Icon,placeholder}) => (
  <div>
    <label className="block text-sm font-medium text-slate-700 mb-2">{label}</label>
    <div className="relative">
      <Icon className="w-4 h-4 text-slate-400 absolute left-3 top-1/2 transform -translate-y-1/2" />
      <input
        type="text"
        value={value}
        onChange={(e)=>onChange(e.target.value)}
        placeholder={placeholder}
        className="w-full pl-10 pr-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500"
      />
    </div>
  </div>
)

const FilterSelect: React.FC<{label:string,value:any,onChange:(v:any)=>void,Icon:any,options:string[]}> = ({label,value,onChange,Icon,options}) => (
  <div>
    <label className="block text-sm font-medium text-slate-700 mb-2">{label}</label>
    <div className="relative">
      <Icon className="w-4 h-4 text-slate-400 absolute left-3 top-1/2 transform -translate-y-1/2" />
      <select value={value} onChange={e=>onChange(e.target.value)} className="w-full pl-10 pr-4 py-2 border border-slate-300 rounded-lg focus:ring-2 focus:ring-blue-500 focus:border-blue-500">
        {options.map(opt=><option key={opt} value={opt}>{opt}</option>)}
      </select>
    </div>
  </div>
)

const SortIndicator: React.FC<{ active: boolean; direction: SortDirection }> = ({ active, direction }) => {
  if (!active) {
    return <ArrowUpDown className="w-3 h-3 text-slate-400" />
  }
  return direction === "asc" ? (
    <ChevronUp className="w-3 h-3 text-blue-600" />
  ) : (
    <ChevronDown className="w-3 h-3 text-blue-600" />
  )
}

const LogTable: React.FC<{
  logs: LogEntry[]
  getChangeTypeIcon: (t: string) => JSX.Element
  getQualityIndicator: (q: string) => JSX.Element
  onSort: (key: SortKey) => void
  sortKey: SortKey
  sortDirection: SortDirection
}> = ({ logs, getChangeTypeIcon, getQualityIndicator, onSort, sortKey, sortDirection }) => {
  const headers: Array<{ label: string; key: SortKey | null; className?: string }> = [
    { label: "Timestamp", key: "timestamp" },
    { label: "Node", key: "name" },
    { label: "Value", key: "value" },
    { label: "Change Type", key: "changeType" },
    { label: "Client", key: "clientId" },
    { label: "Quality", key: "quality" },
  ]

  return (
  <div className="bg-white rounded-xl shadow-sm border border-slate-200">
    <div className="px-6 py-4 border-b border-slate-200">
      <h3 className="text-lg font-semibold text-slate-900">Recent Activity</h3>
    </div>
    <div className="overflow-x-auto">
      <table className="w-full">
        <thead className="bg-slate-50">
          <tr>
            {headers.map(({ label, key, className }) => {
              const isSortable = key !== null
              const isActive = isSortable && key === sortKey
              return (
                <th
                  key={label}
                  className={`px-6 py-3 text-left text-xs font-medium uppercase tracking-wider ${className ?? "text-slate-500"}`}
                >
                  {isSortable ? (
                    <button
                      type="button"
                      onClick={() => onSort(key!)}
                      className="flex items-center gap-1 text-slate-600 hover:text-blue-600"
                    >
                      <span>{label}</span>
                      <SortIndicator active={isActive} direction={sortDirection} />
                    </button>
                  ) : (
                    <span>{label}</span>
                  )}
                </th>
              )
            })}
          </tr>
        </thead>
        <tbody className="bg-white divide-y divide-slate-200">
          {logs.map(log=>(
            <tr key={log.id} className="hover:bg-slate-50">
              <td className="px-6 py-4 whitespace-nowrap text-sm text-slate-900">
                <div className="flex flex-col">
                  <span>{log.timestamp.toLocaleDateString()}</span>
                  <span className="text-xs text-slate-500">{log.timestamp.toLocaleTimeString()}</span>
                </div>
              </td>
              <td className="px-6 py-4 text-sm text-slate-900">
                <div className="flex flex-col">
                  <span className="font-medium">{log.name}</span>
                  <span className="text-xs text-slate-500 font-mono">{log.identifier}</span>
                </div>
              </td>
              <td className="px-6 py-4 whitespace-nowrap text-sm text-slate-900">
                <div className="flex flex-col">
                  <span className="font-mono">{log.value}</span>
                  {log.previousValue !== undefined && log.previousValue !== log.value && (
                    <span className="text-xs text-slate-500">was: {log.previousValue}</span>
                  )}
                </div>
              </td>
              <td className="px-6 py-4 whitespace-nowrap">
                <div className="flex items-center space-x-2">{getChangeTypeIcon(log.changeType)}<span className="text-sm font-medium text-slate-900 capitalize">{log.changeType}</span></div>
              </td>
              <td className="px-6 py-4 whitespace-nowrap text-sm text-slate-500">{log.clientId}</td>
              <td className="px-6 py-4 whitespace-nowrap">
                <div className="flex items-center space-x-2">{getQualityIndicator(log.quality)}<span className="text-sm text-slate-900">{log.quality}</span></div>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  </div>
  )
}

const Pagination: React.FC<{currentPage:number,totalPages:number,setCurrentPage:React.Dispatch<React.SetStateAction<number>>,itemsPerPage:number,filteredLogs:LogEntry[]}> = ({currentPage,totalPages,setCurrentPage,itemsPerPage,filteredLogs}) => (
  <div className="px-6 py-4 border-t border-slate-200 flex items-center justify-between">
    <div className="text-sm text-slate-700">
      Showing {(currentPage-1)*itemsPerPage+1} to {Math.min(currentPage*itemsPerPage, filteredLogs.length)} of {filteredLogs.length} results
    </div>
    <div className="flex items-center space-x-2">
    <button onClick={()=>setCurrentPage(prev => Math.max(1, prev-1))} disabled={currentPage===1} className="px-3 py-1 text-sm border border-slate-300 rounded-md hover:bg-slate-50 disabled:opacity-50 disabled:cursor-not-allowed">Previous</button>
      <div className="flex items-center space-x-1">
        {Array.from({length: Math.min(5,totalPages)}, (_,i)=>{
          const page=i+Math.max(1,currentPage-2);
          if(page>totalPages) return null;
          return <button key={page} onClick={()=>setCurrentPage(page)} className={`px-3 py-1 text-sm rounded-md ${currentPage===page?"bg-blue-600 text-white":"border border-slate-300 hover:bg-slate-50"}`}>{page}</button>})}
      </div>
      <button onClick={()=>setCurrentPage(prev => Math.min(totalPages, prev+1))} disabled={currentPage===totalPages} className="px-3 py-1 text-sm border border-slate-300 rounded-md hover:bg-slate-50 disabled:opacity-50 disabled:cursor-not-allowed">Next</button>
    </div>
  </div>
)
