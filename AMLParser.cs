using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Xml.Linq;

namespace SimPEAly
{
    /// <summary>
    /// Parses AML files to extract OPC UA items.
    /// </summary>
    public static class AmlParser
    {
        /// <summary>
        /// Parses an AML file and returns a list of OPC UA items.
        /// </summary>
        public static List<AmlOpcUaItem> Parse(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"AML file not found: {path}");

            var items = new List<AmlOpcUaItem>();

            XDocument doc;
            try
            {
                doc = XDocument.Load(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Failed to load AML XML: {ex.Message}");
                return items;
            }

            Console.WriteLine("🔍 Parsing AML file...");

            // First try to parse CAEX/ExternalInterface-based AML (common in AML with OPC UA mapping)
            var externalInterfaces = doc
                .Descendants()
                .Where(e => e.Name.LocalName == "ExternalInterface")
                .Where(e =>
                {
                    var r = e.Attribute("RefBaseClassPath")?.Value;
                    return r != null && r.EndsWith("OPCUAItem", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();

            if (externalInterfaces.Any())
            {
                Console.WriteLine($"🔍 Found {externalInterfaces.Count} ExternalInterface elements with RefBaseClassPath ending in OPCUAItem.");

                foreach (var ext in externalInterfaces)
                {
                    var item = new AmlOpcUaItem
                    {
                        Identifier = ext.Attribute("Name")?.Value ?? Guid.NewGuid().ToString(),
                        Name = ext.Attribute("Name")?.Value ?? "Unnamed"
                    };

                    foreach (var attr in ext.Elements().Where(x => x.Name.LocalName == "Attribute"))
                    {
                        var attrName = attr.Attribute("Name")?.Value?.ToLowerInvariant();
                        var valueText = attr.Elements().FirstOrDefault(x => x.Name.LocalName == "Value")?.Value ?? string.Empty;

                        switch (attrName)
                        {
                            case "access":
                                if (byte.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var access))
                                    item.Access = access;
                                break;
                            case "identifier":
                                item.Identifier = valueText;
                                break;
                            case "namespace":
                                item.Namespace = valueText;
                                break;
                            case "datatype":
                                item.DataType = valueText;
                                break;
                            case "description":
                                item.Description = valueText;
                                break;
                            case "value":
                                item.Value = ParseValue(valueText, item.DataType);
                                break;
                        }
                    }

                    items.Add(item);
                }

                return items;
            }

            // Fallback: parse simplified schema like Manifest.aml
            // <AutomationML><Variables><Variable id name type initial /></Variables></AutomationML>
            var variableElements = doc.Descendants().Where(x => x.Name.LocalName == "Variable").ToList();
            if (variableElements.Any())
            {
                Console.WriteLine($"🔍 Found {variableElements.Count} Variable elements (simplified AML schema).");

                foreach (var v in variableElements)
                {
                    var identifier = v.Attribute("id")?.Value ?? Guid.NewGuid().ToString();
                    var name = v.Attribute("name")?.Value ?? identifier;
                    var dataType = v.Attribute("type")?.Value ?? "String";
                    var initial = v.Attribute("initial")?.Value ?? string.Empty;

                    var item = new AmlOpcUaItem
                    {
                        Identifier = identifier,
                        Name = name,
                        DataType = dataType,
                        Value = ParseValue(initial, dataType)
                    };

                    items.Add(item);
                }

                return items;
            }

            Console.WriteLine("ℹ️ No recognized AML structures found (ExternalInterface OPCUAItem or Variables/Variable). Returning empty list.");
            return items;
        }

        /// <summary>
        /// Converts string value from AML to the appropriate .NET type based on data type.
        /// </summary>
        private static object ParseValue(string valueText, string dataType)
        {
            try
            {
                var style = NumberStyles.Float | NumberStyles.AllowThousands;
                var culture = CultureInfo.InvariantCulture;
                return dataType?.ToLowerInvariant() switch
                {
                    "int" or "int32" or "integer" => int.TryParse(valueText, NumberStyles.Integer, culture, out var i) ? i : 0,
                    "long" or "int64" => long.TryParse(valueText, NumberStyles.Integer, culture, out var l) ? l : 0L,
                    "double" or "float" or "real" => double.TryParse(valueText, style, culture, out var d) ? d : 0.0,
                    "decimal" => decimal.TryParse(valueText, style, culture, out var m) ? m : 0m,
                    "bool" or "boolean" => bool.TryParse(valueText, out var b) ? b : false,
                    "datetime" => DateTime.TryParse(valueText, culture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt) ? dt : DateTime.UtcNow,
                    "byte" => byte.TryParse(valueText, NumberStyles.Integer, culture, out var by) ? by : (byte)0,
                    _ => valueText // default string
                };
            }
            catch
            {
                return valueText;
            }
        }
    }
}
