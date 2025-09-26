using System;

namespace SimPEAly
{
    /// <summary>
    /// Represents an OPC UA Item extracted from AML ExternalInterface elements
    /// where RefBaseClassPath ends with /OPCUAItem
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
        /// Initial value from Value attribute
        /// </summary>
        public object Value { get; set; } = 0.0; // Default to double value

        /// <summary>
        /// DataType of the value
        /// </summary>
        public string DataType { get; set; } = "Double";

        /// <summary>
        /// Returns a string representation of the OpcUaItem
        /// </summary>
        public override string ToString()
        {
            return $"Name: {Name}, Identifier: {Identifier}, Namespace: {Namespace}, Access: {Access}";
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
        public bool HasReadAccess()
        {
            return Access == 1 || Access == 3;
        }

        /// <summary>
        /// Checks if the item has write access
        /// </summary>
        public bool HasWriteAccess()
        {
            return Access == 2 || Access == 3;
        }
    }
}