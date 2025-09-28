using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace SimPEAly
{
    /// <summary>
    /// Parses AML files to extract OPC UA items and simulation parameters.
    /// </summary>
    public static class AmlParser
    {
        public static List<AmlOpcUaItem> Parse(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"AML file not found: {path}");

            try
            {
                var doc = XDocument.Load(path);
                return Parse(doc);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Failed to load AML XML: {ex.Message}");
                return new List<AmlOpcUaItem>();
            }
        }

        internal static List<AmlOpcUaItem> Parse(XDocument doc)
        {
            var items = new List<AmlOpcUaItem>();

            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;

            IEnumerable<XElement> Descendants(string localName) =>
                ns == XNamespace.None
                    ? doc.Descendants(localName)
                    : doc.Descendants(ns + localName);

            IEnumerable<XElement> Elements(XElement parent, string localName) =>
                ns == XNamespace.None
                    ? parent.Elements(localName)
                    : parent.Elements(ns + localName);

            XElement? Element(XElement parent, string localName) =>
                ns == XNamespace.None
                    ? parent.Element(localName)
                    : parent.Element(ns + localName);

            foreach (var ext in Descendants("ExternalInterface"))
            {
                var refPath = ext.Attribute("RefBaseClassPath")?.Value ?? string.Empty;
                if (!refPath.Contains("OPCUAItem", StringComparison.OrdinalIgnoreCase))
                    continue;

                var item = new AmlOpcUaItem
                {
                    Identifier = ext.Attribute("Name")?.Value ?? Guid.NewGuid().ToString(),
                    Name = ext.Attribute("Name")?.Value ?? "Unnamed",
                    Description = ext.Attribute("Description")?.Value ?? "OPC UA Item"
                };

                foreach (var attr in Elements(ext, "Attribute"))
                {
                    var attrName = attr.Attribute("Name")?.Value?.Trim().ToLowerInvariant();
                    var valueText = Element(attr, "Value")?.Value
                                   ?? attr.Attribute("Value")?.Value
                                   ?? string.Empty;

                    switch (attrName)
                    {
                        case "access":
                            if (byte.TryParse(valueText, out var access))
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

                        case "value":
                            var parsedValue = ParseValue(valueText, item.DataType);
                            item.Value = parsedValue?.ToString() ?? string.Empty;
                            break;

                        case "description":
                            item.Description = valueText;
                            break;

                        case "minvalue":
                            if (double.TryParse(valueText, out var minVal))
                                item.MinValue = minVal;
                            break;

                        case "maxvalue":
                            if (double.TryParse(valueText, out var maxVal))
                                item.MaxValue = maxVal;
                            break;

                        case "step":
                            if (double.TryParse(valueText, out var stepVal))
                                item.Step = stepVal;
                            break;

                        case "pattern":
                            item.Pattern = valueText;
                            break;

                        case "performancetag" or "performancemetric":
                            item.PerformanceTag = valueText;
                            break;
                    }
                }

                if (string.IsNullOrWhiteSpace(item.Namespace))
                    item.Namespace = ext.Attribute("Namespace")?.Value ?? string.Empty;

                items.Add(item);
            }

            return items;
        }

        internal static object? ParseValue(string valueText, string dataType)
        {
            try
            {
                return dataType?.ToLowerInvariant() switch
                {
                    "int" or "int32" or "integer" => int.TryParse(valueText, out var i) ? i : 0,
                    "double" or "float" or "real" => double.TryParse(valueText, out var d) ? d : 0.0,
                    "bool" or "boolean" => bool.TryParse(valueText, out var b) ? b : false,
                    "datetime" => DateTime.TryParse(valueText, out var dt) ? dt : DateTime.UtcNow,
                    "byte" => byte.TryParse(valueText, out var by) ? by : (byte)0,
                    _ => valueText
                };
            }
            catch
            {
                return valueText;
            }
        }
    }
}
