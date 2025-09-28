using System;

namespace SimPEAly
{
    /// <summary>
    /// Represents an OPC UA Item extracted from AML ExternalInterface elements
    /// where RefBaseClassPath ends with /OPCUAItem.
    /// JSON-serializable and safe for logging and SignalR.
    /// </summary>
    public class AmlOpcUaItem
    {
        /// <summary>
        /// Name from ExternalInterface Name attribute - used for folder name in UA server
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Unique NodeId from Identifier attribute
        /// </summary>
        public string Identifier { get; set; } = string.Empty;

        /// <summary>
        /// Namespace from Namespace attribute - used in node creation
        /// </summary>
        public string Namespace { get; set; } = "http://simpealy.local/UA/MTP/";

        /// <summary>
        /// Access permissions from Access attribute
        /// [0]=NoAccess; [1]=Read; [2]=Write; [3]=Read/Write
        /// </summary>
        public byte Access { get; set; } = 3; // Default to Read/Write

        /// <summary>
        /// Description from Description attribute - used as description node
        /// </summary>
        public string Description { get; set; } = "OPC UA Item";

        /// <summary>
        /// Current value as string for JSON safety
        /// </summary>
        public string Value { get; set; } = "0.0"; // Store as string for logging/serialization

        /// <summary>
        /// DataType of the value
        /// </summary>
        public string DataType { get; set; } = "Double";

    /// <summary>
    /// Optional minimum value for simulation hints
    /// </summary>
    public double? MinValue { get; set; }

    /// <summary>
    /// Optional maximum value for simulation hints
    /// </summary>
    public double? MaxValue { get; set; }

    /// <summary>
    /// Optional increment/step used for deterministic patterns
    /// </summary>
    public double? Step { get; set; }

    /// <summary>
    /// Optional pattern hint (random|linear|sin|hold)
    /// </summary>
    public string? Pattern { get; set; }

    /// <summary>
    /// Optional semantic hint to associate this item with performance metrics.
    /// </summary>
    public string? PerformanceTag { get; set; }

        /// <summary>
        /// Timestamp for last update or logging
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Returns a string representation of the OpcUaItem
        /// </summary>
        public override string ToString()
        {
            return $"Name: {Name}, Identifier: {Identifier}, Namespace: {Namespace}, Access: {Access}, Value: {Value}";
        }

        /// <summary>
        /// Creates a shallow copy of the current item (value semantics for repository consumers).
        /// </summary>
        public AmlOpcUaItem Clone()
        {
            return new AmlOpcUaItem
            {
                Name = Name,
                Identifier = Identifier,
                Namespace = Namespace,
                Access = Access,
                Description = Description,
                Value = Value,
                DataType = DataType,
                MinValue = MinValue,
                MaxValue = MaxValue,
                Step = Step,
                Pattern = Pattern,
                PerformanceTag = PerformanceTag,
                Timestamp = Timestamp
            };
        }

        /// <summary>
        /// Gets the access mode as a human-readable string
        /// </summary>
        public string GetAccessModeString()
        {
            return Access switch
            {
                0 => "NoAccess",
                1 => "Read",
                2 => "Write",
                3 => "Read/Write",
                _ => "Unknown"
            };
        }

        /// <summary>
        /// Checks if the item has read access
        /// </summary>
        public bool HasReadAccess() => Access == 1 || Access == 3;

        /// <summary>
        /// Checks if the item has write access
        /// </summary>
        public bool HasWriteAccess() => Access == 2 || Access == 3;
    }
}
