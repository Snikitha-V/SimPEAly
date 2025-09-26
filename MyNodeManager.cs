using System;
using System.Collections.Generic;
using Opc.Ua;
using Opc.Ua.Server;

namespace SimPEAly
{
    public class MyNodeManager : CustomNodeManager2
    {
        private readonly List<AmlOpcUaItem> _items;
        private readonly Dictionary<string, BaseDataVariableState> _variables;
        
        public Dictionary<string, BaseDataVariableState> Variables => _variables;

        public MyNodeManager(IServerInternal server, ApplicationConfiguration config, List<AmlOpcUaItem> items)
            : base(server, config, new[] { "http://simpealy.local/UA/MTP/" })
        {
            _items = items ?? throw new ArgumentNullException(nameof(items));
            _variables = new Dictionary<string, BaseDataVariableState>();
        }

        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            lock (Lock)
            {
                var objectsFolder = (FolderState)FindPredefinedNode(ObjectIds.ObjectsFolder, typeof(FolderState));

                var mtpFolder = new FolderState(objectsFolder)
                {
                    NodeId = new NodeId("MTPItems", NamespaceIndex),
                    BrowseName = new QualifiedName("MTPItems", NamespaceIndex),
                    DisplayName = "MTPItems",
                    TypeDefinitionId = ObjectTypeIds.FolderType
                };

                objectsFolder.AddChild(mtpFolder);
                AddPredefinedNode(SystemContext, mtpFolder);

                int createdCount = 0;

                foreach (var item in _items)
                {
                    try
                    {
                        var variable = new BaseDataVariableState(mtpFolder)
                        {
                            NodeId = new NodeId(item.Identifier, NamespaceIndex),
                            BrowseName = new QualifiedName(item.Name, NamespaceIndex),
                            DisplayName = item.Name,
                            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
                            DataType = MapDataType(item.DataType),
                            ValueRank = ValueRanks.Scalar,
                            Value = item.Value,
                            AccessLevel = HasWriteAccess(item) ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                            UserAccessLevel = HasWriteAccess(item) ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                            StatusCode = StatusCodes.Good,
                            Timestamp = DateTime.UtcNow
                        };

                        if (HasWriteAccess(item))
                            variable.OnWriteValue = OnWriteValue;

                        mtpFolder.AddChild(variable);
                        AddPredefinedNode(SystemContext, variable);
                        _variables[item.Identifier] = variable;
                        createdCount++;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"⚠️ Failed to create node '{item.Name}': {ex.Message}");
                    }
                }

                Console.WriteLine($"✅ Total nodes created: {createdCount}");
            }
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
            if (node is BaseDataVariableState variable)
            {
                variable.Value = value;
                variable.Timestamp = DateTime.UtcNow;
                variable.ClearChangeMasks(SystemContext, false);
                Console.WriteLine($"✏️ Value written: {variable.DisplayName} = {value}");
                return ServiceResult.Good;
            }

            return ServiceResult.Create(StatusCodes.BadNotWritable, "Node is not writable");
        }

        /// <summary>
        /// Updates a node's value programmatically.
        /// </summary>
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

        private static bool HasWriteAccess(AmlOpcUaItem item) => item?.Access > 1;

        private static NodeId MapDataType(string amlType)
        {
            return amlType?.ToLowerInvariant() switch
            {
                "int" or "int32" or "integer" => DataTypeIds.Int32,
                "double" or "float" or "real" => DataTypeIds.Double,
                "bool" or "boolean" => DataTypeIds.Boolean,
                "datetime" => DataTypeIds.DateTime,
                _ => DataTypeIds.String
            };
        }
    }
}
