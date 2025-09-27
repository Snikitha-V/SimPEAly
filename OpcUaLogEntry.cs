using System;

namespace SimPEAly
{
    /// <summary>
    /// Represents a single change event for an OPC UA variable.
    /// </summary>
    public sealed class OpcUaLogEntry
    {
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        public string Identifier { get; set; } = string.Empty;

        public string? Name { get; set; }

        public string? Namespace { get; set; }

        public string? DataType { get; set; }

        public string Value { get; set; } = string.Empty;

        public string? PreviousValue { get; set; }

        public string? ChangeType { get; set; }

        public string? ClientId { get; set; }

        public string? Quality { get; set; }

        public string? ModuleId { get; set; }

        public override string ToString()
        {
            return $"[{Timestamp:u}] {Identifier} = {Value} ({ChangeType})";
        }
    }
}
