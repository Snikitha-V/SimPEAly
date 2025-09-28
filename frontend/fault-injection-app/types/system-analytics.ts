// Backend trimmed many counters; keep them optional so UI doesn't break
export interface SystemAnalyticsSnapshot {
  startedAt: string | null
  uptimeSeconds: number
  serverStatus: string
  mtpLoaded: boolean
  totalErrors: number
  // Deprecated/trimmed fields (made optional)
  activeConnections?: number
  totalConnections?: number
  totalDataPoints?: number
  totalWrites?: number
  totalUploads?: number
  totalLogEntries?: number
  lastDataPointAt?: string | null
  lastManualWriteAt?: string | null
  lastUploadAt?: string | null
  totalNodes?: number
  writableNodes?: number
}
