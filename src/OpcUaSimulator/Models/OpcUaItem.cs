using System;

namespace OpcUaSimulator.Models
{
    /// <summary>
    /// Represents an OPC UA variable item defined in AML manifest.
    /// </summary>
    public class OpcUaItem
    {
        /// <summary>
        /// Gets or sets the unique identifier of the node (OPC UA NodeId string).
        /// </summary>
        public string NodeId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the human-readable browse name of the node.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the OPC UA data type identifier (e.g., Int32, Double, String, Boolean, DateTime).
        /// </summary>
        public string DataType { get; set; } = "String";

        /// <summary>
        /// Gets or sets the initial value of the node.
        /// </summary>
        public object? InitialValue { get; set; }

        /// <summary>
        /// Gets or sets the unit of the variable (if applicable).
        /// </summary>
        public string? Unit { get; set; }

        /// <summary>
        /// Gets or sets the access level of the node (Read, Write or ReadWrite).
        /// </summary>
        public AccessLevel Access { get; set; } = AccessLevel.ReadWrite;
    }

    /// <summary>
    /// Defines the access levels for an OPC UA variable.
    /// </summary>
    public enum AccessLevel
    {
        /// <summary>Read-only access.</summary>
        Read = 1,
        /// <summary>Write-only access.</summary>
        Write = 2,
        /// <summary>Read and write access.</summary>
        ReadWrite = 3
    }
}