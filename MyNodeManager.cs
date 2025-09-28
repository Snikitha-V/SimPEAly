using System;
using System.Collections.Generic;
using Opc.Ua;
using Opc.Ua.Server;

namespace SimPEAly
{
    /// <summary>
    /// Simplified NodeManager: only AML-derived variables (all legacy MTP constructs removed).
    /// </summary>
    public class MyNodeManager : CustomNodeManager2
    {
        private readonly List<AmlOpcUaItem> _items;
        private readonly Dictionary<string, BaseDataVariableState> _variables = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AmlOpcUaItem> _metadata = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<string, BaseDataVariableState> Variables => _variables;
        public IReadOnlyDictionary<string, AmlOpcUaItem> Metadata => _metadata;

        public MyNodeManager(IServerInternal server, ApplicationConfiguration config, List<AmlOpcUaItem> items)
            : base(server, config, new[] { "http://simpealy.local/UA/MTP/" })
        {
            _items = items ?? throw new ArgumentNullException(nameof(items));
        }

        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            lock (Lock)
            {
                if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out IList<IReference>? refs))
                {
                    refs = new List<IReference>();
                    externalReferences[ObjectIds.ObjectsFolder] = refs;
                }

                var itemsFolder = new FolderState(null)
                {
                    NodeId = new NodeId("MTPItems", NamespaceIndex),
                    BrowseName = new QualifiedName("MTPItems", NamespaceIndex),
                    DisplayName = new LocalizedText("MTPItems"),
                    TypeDefinitionId = ObjectTypeIds.FolderType,
                    SymbolicName = "MTPItems"
                };

                refs.Add(new NodeStateReference(ReferenceTypes.Organizes, false, itemsFolder.NodeId));
                itemsFolder.AddReference(ReferenceTypes.Organizes, true, ObjectIds.ObjectsFolder);
                AddPredefinedNode(SystemContext, itemsFolder);

                int created = 0;
                foreach (var item in _items)
                {
                    try
                    {
                        var variable = CreateVariable(item, itemsFolder);
                        itemsFolder.AddChild(variable);
                        AddPredefinedNode(SystemContext, variable);
                        _variables[item.Identifier] = variable;
                        _metadata[item.Identifier] = item;
                        created++;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"⚠️ Failed to create node '{item?.Identifier ?? "?"}': {ex.Message}");
                    }
                }
                Console.WriteLine($"✅ AddressSpace ready. Nodes created: {created}");
            }
        }

        private BaseDataVariableState CreateVariable(AmlOpcUaItem item, NodeState parent)
        {
            var writable = item.HasWriteAccess();
            var variable = new BaseDataVariableState(parent)
            {
                NodeId = new NodeId(item.Identifier, NamespaceIndex),
                BrowseName = new QualifiedName(item.Name, NamespaceIndex),
                DisplayName = item.Name,
                TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
                DataType = MapDataType(item.DataType),
                ValueRank = ValueRanks.Scalar,
                Value = item.Value,
                AccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                UserAccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                StatusCode = Opc.Ua.StatusCodes.Good,
                Timestamp = DateTime.UtcNow
            };

            if (writable)
            {
                variable.OnWriteValue = OnWriteValue;
            }

            return variable;
        }

        private ServiceResult OnWriteValue(ISystemContext ctx, NodeState node, NumericRange range, QualifiedName enc, ref object value, ref StatusCode status, ref DateTime timestamp)
        {
            if (node is not BaseDataVariableState variable)
                return ServiceResult.Create(Opc.Ua.StatusCodes.BadNotWritable, "Node is not writable");

            variable.Value = value;
            variable.Timestamp = DateTime.UtcNow;
            variable.ClearChangeMasks(SystemContext, false);
            Console.WriteLine($"✏️ Write: {variable.DisplayName} = {value}");
            return ServiceResult.Good;
        }

        public bool UpdateNodeValue(string identifier, object newValue)
        {
            if (_variables.TryGetValue(identifier, out var variable))
            {
                variable.Value = newValue;
                variable.Timestamp = DateTime.UtcNow;
                variable.ClearChangeMasks(SystemContext, false);
                return true;
            }
            return false;
        }

        public void UpdateMetadata(AmlOpcUaItem item)
        {
            if (!string.IsNullOrWhiteSpace(item?.Identifier))
            {
                _metadata[item.Identifier] = item;
            }
        }

        private static NodeId MapDataType(string amlType) => amlType?.ToLowerInvariant() switch
        {
            "int" or "int32" or "integer" => DataTypeIds.Int32,
            "double" or "float" or "real" => DataTypeIds.Double,
            "bool" or "boolean" => DataTypeIds.Boolean,
            "datetime" => DataTypeIds.DateTime,
            _ => DataTypeIds.String
        };

        public List<object> GetAddressSpaceJson()
        {
            var list = new List<object>();
            foreach (var (id, variable) in _variables)
            {
                _metadata.TryGetValue(id, out var meta);
                var access = variable.UserAccessLevel == AccessLevels.CurrentReadOrWrite ? "ReadWrite" : "Read";
                list.Add(new
                {
                    nodeId = variable.NodeId?.ToString() ?? id,
                    identifier = id,
                    displayName = variable.DisplayName?.Text ?? id,
                    nodeClass = variable.NodeClass.ToString(),
                    dataType = meta?.DataType ?? variable.DataType?.Identifier?.ToString(),
                    namespaceUri = meta?.Namespace ?? string.Empty,
                    value = variable.Value,
                    accessLevel = access
                });
            }
            return list;
        }
    }
}
