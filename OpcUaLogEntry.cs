using System;

namespace SimPEAly
{
    /// <summary>
    /// Represents a single OPC UA log entry persisted to SQLite and streamed to clients.
    /// </summary>
    public class OpcUaLogEntry
    {
        public long Id { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string Identifier { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Namespace { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string? PreviousValue { get; set; }
        public string ChangeType { get; set; } = "subscription";
        public string? ClientId { get; set; }
        public string Quality { get; set; } = "Good";
    }
}
