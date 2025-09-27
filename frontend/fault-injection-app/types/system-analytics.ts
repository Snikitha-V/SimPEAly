export interface SystemAnalyticsSnapshot {
  startedAt: string | null
  uptimeSeconds: number
  activeConnections: number
  totalConnections: number
  totalDataPoints: number
  totalWrites: number
  totalUploads: number
  totalLogEntries: number
  totalErrors: number
  lastDataPointAt?: string | null
  lastManualWriteAt?: string | null
  lastUploadAt?: string | null
  totalNodes: number
  writableNodes: number
  mtpLoaded: boolean
  serverStatus: string
}
