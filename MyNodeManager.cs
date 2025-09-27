using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Opc.Ua;
using Opc.Ua.Server;

namespace SimPEAly
{
    public sealed class MyNodeManager : CustomNodeManager2
    {
        private readonly IReadOnlyList<AmlOpcUaItem> _items;
        private readonly Dictionary<string, BaseDataVariableState> _variables;
        private readonly Dictionary<string, AmlOpcUaItem> _metadata;
        private readonly Dictionary<string, BaseDataVariableState> _moduleStateNodes;
        private readonly MtpModel _model;

        public MyNodeManager(
            IServerInternal server,
            ApplicationConfiguration config,
            IReadOnlyList<AmlOpcUaItem> items,
            MtpModel model)
            : base(server, config, new[] { "http://simpealy.local/UA/MTP/" })
        {
            _items = items ?? throw new ArgumentNullException(nameof(items));
            _model = model ?? MtpModel.Empty;
            _variables = new Dictionary<string, BaseDataVariableState>(StringComparer.OrdinalIgnoreCase);
            _metadata = new Dictionary<string, AmlOpcUaItem>(StringComparer.OrdinalIgnoreCase);
            _moduleStateNodes = new Dictionary<string, BaseDataVariableState>(StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyDictionary<string, BaseDataVariableState> Variables => _variables;

        public IReadOnlyDictionary<string, AmlOpcUaItem> Metadata => _metadata;

        public IReadOnlyDictionary<string, BaseDataVariableState> ModuleStateNodes => _moduleStateNodes;

        public MtpModel MtpModel => _model;

        public ISystemContext SystemContextRef => SystemContext;

        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            lock (Lock)
            {
                try
                {
                    var objectsFolder = (FolderState)FindPredefinedNode(ObjectIds.ObjectsFolder, typeof(FolderState));
                    if (objectsFolder == null)
                    {
                        throw new InvalidOperationException("Objects folder not found in the OPC UA server.");
                    }

                    var mtpFolder = new FolderState(objectsFolder)
                    {
                        NodeId = new NodeId("MTPItems", NamespaceIndex),
                        BrowseName = new QualifiedName("MTPItems", NamespaceIndex),
                        DisplayName = new LocalizedText("en", "MTPItems"),
                        TypeDefinitionId = ObjectTypeIds.FolderType
                    };

                    objectsFolder.AddChild(mtpFolder);
                    AddPredefinedNode(SystemContext, mtpFolder);

                    var created = 0;
                    foreach (var item in _items)
                    {
                        var variable = CreateVariable(mtpFolder, item);
                        _variables[item.Identifier] = variable;
                        _metadata[item.Identifier] = item.Clone();

                        if (_model.ModulesById.Values.Any(module => string.Equals(module.StateNodeId, item.Identifier, StringComparison.OrdinalIgnoreCase)))
                        {
                            _moduleStateNodes[item.Identifier] = variable;
                        }

                        created++;
                    }

                    Console.WriteLine($"✅ OPC UA address space initialized with {created} nodes");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Failed to create address space: {ex.Message}");
                    throw;
                }
            }
        }

        public bool TryWriteNodeValue(string identifier, object? value)
        {
            if (!_variables.TryGetValue(identifier, out var variable))
            {
                return false;
            }

            ApplyValue(variable, value);
            if (_metadata.TryGetValue(identifier, out var metadata))
            {
                metadata.SetValue(FormatValue(value));
            }

            return true;
        }

        private BaseDataVariableState CreateVariable(NodeState parent, AmlOpcUaItem item)
        {
            var node = new BaseDataVariableState(parent)
            {
                NodeId = new NodeId(item.Identifier, NamespaceIndex),
                BrowseName = new QualifiedName(item.Name ?? item.Identifier, NamespaceIndex),
                DisplayName = new LocalizedText("en", item.Name ?? item.Identifier),
                Description = new LocalizedText("en", item.Description ?? string.Empty),
                DataType = MapDataType(item.DataType),
                ValueRank = ValueRanks.Scalar,
                AccessLevel = item.HasWriteAccess() ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                UserAccessLevel = item.HasWriteAccess() ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                Historizing = false
            };

            node.Value = ConvertInitialValue(item);
            node.StatusCode = StatusCodes.Good;
            node.Timestamp = DateTime.UtcNow;

            if (item.HasWriteAccess())
            {
                node.OnWriteValue = OnWriteValue;
            }

            parent.AddChild(node);
            AddPredefinedNode(SystemContext, node);
            return node;
        }

        private ServiceResult OnWriteValue(
            ISystemContext context,
            NodeState node,
            NumericRange indexRange,
            QualifiedName dataEncoding,
            ref object value,
            ref StatusCode statusCode,
            ref DateTime timestamp)
        {
            if (node is not BaseDataVariableState variable)
            {
                return ServiceResult.Create(StatusCodes.BadNotWritable, "Node is not writable");
            }

            ApplyValue(variable, value);

            var identifier = variable.NodeId.Identifier?.ToString();
            if (!string.IsNullOrWhiteSpace(identifier) && _metadata.TryGetValue(identifier, out var metadata))
            {
                metadata.SetValue(FormatValue(value));
            }

            Console.WriteLine($"✏️ Client write: {variable.DisplayName.Text} = {FormatValue(value)}");
            return ServiceResult.Good;
        }

        private void ApplyValue(BaseDataVariableState variable, object? value)
        {
            variable.Value = value;
            variable.StatusCode = StatusCodes.Good;
            variable.Timestamp = DateTime.UtcNow;
            variable.ClearChangeMasks(SystemContext, false);
        }

        private object? ConvertInitialValue(AmlOpcUaItem item)
        {
            if (string.IsNullOrWhiteSpace(item.Value))
            {
                return item.DataType?.Equals("boolean", StringComparison.OrdinalIgnoreCase) == true ? false : item.Value;
            }

            var type = item.DataType?.ToLowerInvariant() ?? "string";
            var text = item.Value;

            return type switch
            {
                "bool" or "boolean" => bool.TryParse(text, out var b) ? b : text == "1",
                "byte" => byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var byteValue) ? byteValue : 0,
                "int" or "int32" or "integer" => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue) ? intValue : 0,
                "long" or "int64" => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longValue) ? longValue : 0L,
                "double" or "float" or "real" => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleValue) ? doubleValue : 0.0,
                "datetime" => DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dateValue) ? dateValue : DateTime.UtcNow,
                _ => text
            };
        }

        private NodeId MapDataType(string? amlType)
        {
            var type = amlType?.Trim().ToLowerInvariant();
            return type switch
            {
                "bool" or "boolean" => DataTypeIds.Boolean,
                "byte" => DataTypeIds.Byte,
                "sbyte" => DataTypeIds.SByte,
                "int" or "int32" or "integer" => DataTypeIds.Int32,
                "uint" or "uint32" => DataTypeIds.UInt32,
                "long" or "int64" => DataTypeIds.Int64,
                "ulong" or "uint64" => DataTypeIds.UInt64,
                "float" => DataTypeIds.Float,
                "double" or "real" => DataTypeIds.Double,
                "datetime" => DataTypeIds.DateTime,
                _ => DataTypeIds.String
            };
        }

        private static string FormatValue(object? value)
        {
            return value switch
            {
                null => string.Empty,
                DateTime dateTime => dateTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty
            };
        }
    }
}
