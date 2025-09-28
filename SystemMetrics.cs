using System;
using System.Threading;

namespace SimPEAly
{
    public sealed class SystemMetrics
    {
        private long _totalConnections;
        private long _activeConnections;
        private long _totalDataPoints;
        private long _totalWrites;
        private long _totalUploads;
        private long _totalLogEntries;
        private long _totalErrors;

        private DateTime? _lastDataPointAt;
        private DateTime? _lastManualWriteAt;
        private DateTime? _lastUploadAt;

        public DateTime StartedAt { get; } = DateTime.UtcNow;

        public void TrackClientConnected()
        {
            Interlocked.Increment(ref _totalConnections);
            Interlocked.Increment(ref _activeConnections);
        }

        public void TrackClientDisconnected()
        {
            var current = Interlocked.Decrement(ref _activeConnections);
            if (current < 0)
            {
                Interlocked.Exchange(ref _activeConnections, 0);
            }
        }

        public void TrackDataPoint()
        {
            Interlocked.Increment(ref _totalDataPoints);
            Interlocked.Increment(ref _totalLogEntries);
            _lastDataPointAt = DateTime.UtcNow;
        }

        public void TrackManualWrite()
        {
            Interlocked.Increment(ref _totalWrites);
            TrackDataPoint();
            _lastManualWriteAt = DateTime.UtcNow;
        }

        public void TrackMtpUpload()
        {
            Interlocked.Increment(ref _totalUploads);
            _lastUploadAt = DateTime.UtcNow;
        }

        public void TrackLogEntry()
        {
            Interlocked.Increment(ref _totalLogEntries);
        }

        public void TrackError()
        {
            Interlocked.Increment(ref _totalErrors);
        }

        public SystemAnalyticsSnapshot BuildSnapshot(int nodeCount, int writableNodeCount, bool mtpLoaded, string serverStatus)
        {
            return new SystemAnalyticsSnapshot
            {
                StartedAt = StartedAt,
                UptimeSeconds = (DateTime.UtcNow - StartedAt).TotalSeconds,
                ActiveConnections = (int)Math.Max(0, Interlocked.Read(ref _activeConnections)),
                TotalConnections = Interlocked.Read(ref _totalConnections),
                TotalDataPoints = Interlocked.Read(ref _totalDataPoints),
                TotalWrites = Interlocked.Read(ref _totalWrites),
                TotalUploads = Interlocked.Read(ref _totalUploads),
                TotalLogEntries = Interlocked.Read(ref _totalLogEntries),
                TotalErrors = Interlocked.Read(ref _totalErrors),
                LastDataPointAt = _lastDataPointAt,
                LastManualWriteAt = _lastManualWriteAt,
                LastUploadAt = _lastUploadAt,
                TotalNodes = nodeCount,
                WritableNodes = writableNodeCount,
                MtpLoaded = mtpLoaded,
                ServerStatus = serverStatus
            };
        }
    }

    public sealed class SystemAnalyticsSnapshot
    {
        public DateTime StartedAt { get; init; }
        public double UptimeSeconds { get; init; }
        public int ActiveConnections { get; init; }
        public long TotalConnections { get; init; }
        public long TotalDataPoints { get; init; }
        public long TotalWrites { get; init; }
        public long TotalUploads { get; init; }
        public long TotalLogEntries { get; init; }
        public long TotalErrors { get; init; }
        public DateTime? LastDataPointAt { get; init; }
        public DateTime? LastManualWriteAt { get; init; }
        public DateTime? LastUploadAt { get; init; }
        public int TotalNodes { get; init; }
        public int WritableNodes { get; init; }
        public bool MtpLoaded { get; init; }
        public string ServerStatus { get; init; } = "stopped";
    }
}
