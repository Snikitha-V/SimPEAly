using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace SimPEAly
{
    /// <summary>
    /// Parses AML files to extract OPC UA items and simulation metadata.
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

            var seed = 0;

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
                            item.Value = FormatValueString(parsedValue, valueText);
                            break;

                        case "description":
                            item.Description = valueText;
                            break;

                        case "minvalue":
                            if (TryParseDouble(valueText, out var minVal))
                                item.MinValue = minVal;
                            break;

                        case "maxvalue":
                            if (TryParseDouble(valueText, out var maxVal))
                                item.MaxValue = maxVal;
                            break;

                        case "step":
                            if (TryParseDouble(valueText, out var stepVal))
                                item.Step = stepVal;
                            break;

                        case "pattern":
                            item.Pattern = valueText;
                            break;

                        case "performancetag" or "performancemetric":
                            item.PerformanceTag = valueText;
                            break;

                        case "device":
                            item.Device = valueText;
                            break;

                        case "module":
                            item.Module = valueText;
                            break;

                        case "port":
                            item.Port = valueText;
                            break;

                        case "signalrole":
                            item.SignalRole = valueText;
                            break;

                        case "correlationgroup":
                            item.CorrelationGroup = valueText;
                            break;

                        case "correlationfactor":
                            if (TryParseDouble(valueText, out var correlationFactor))
                                item.CorrelationFactor = correlationFactor;
                            break;

                        case "statenode" or "statenodeid":
                            item.StateNodeId = valueText;
                            break;

                        case "commandgroup":
                            item.CommandGroup = valueText;
                            break;
                    }
                }

                if (string.IsNullOrWhiteSpace(item.Namespace))
                    item.Namespace = ext.Attribute("Namespace")?.Value ?? string.Empty;

                if (string.IsNullOrWhiteSpace(item.Pattern))
                {
                    item.Pattern = "sin";
                }

                if (string.IsNullOrWhiteSpace(item.Value))
                {
                    var defaultValue = DeriveDefaultValue(item, seed);
                    item.Value = FormatValueString(defaultValue, defaultValue?.ToString() ?? string.Empty);
                }

                items.Add(item);
                seed++;
            }

            return items;
        }

        internal static object? ParseValue(string valueText, string dataType)
        {
            try
            {
                return dataType?.ToLowerInvariant() switch
                {
                    "int" or "int32" or "integer" => int.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
                        ? i
                        : (int.TryParse(valueText, out i) ? i : valueText),
                    "double" or "float" or "real" => TryParseDouble(valueText, out var d) ? d : valueText,
                    "bool" or "boolean" => bool.TryParse(valueText, out var b) ? b : valueText,
                    "datetime" => DateTime.TryParse(valueText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
                        ? dt
                        : (DateTime.TryParse(valueText, out dt) ? dt : valueText),
                    "byte" => byte.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var by)
                        ? by
                        : (byte.TryParse(valueText, out by) ? by : valueText),
                    _ => valueText
                };
            }
            catch
            {
                return valueText;
            }
        }

        private static object? DeriveDefaultValue(AmlOpcUaItem item, int seed)
        {
            var dataType = item.DataType?.ToLowerInvariant() ?? string.Empty;

            return dataType switch
            {
                "int" or "int32" or "integer" => (int)Math.Round(DeriveNumericValue(item, seed)),
                "double" or "float" or "real" => DeriveNumericValue(item, seed),
                "bool" or "boolean" => seed % 2 == 0,
                "datetime" => DateTime.UtcNow.AddMinutes(seed),
                "byte" => (byte)Math.Clamp(Math.Round(DeriveNumericValue(item, seed)), byte.MinValue, byte.MaxValue),
                _ => string.IsNullOrWhiteSpace(item.Name)
                    ? $"Value_{seed:0000}"
                    : $"{item.Name}_{seed:0000}"
            };
        }

        private static double DeriveNumericValue(AmlOpcUaItem item, int seed)
        {
            var min = item.MinValue;
            var max = item.MaxValue;
            var step = item.Step ?? 1d;
            var multiplier = (seed % 7) + 1;

            double candidate;

            if (min.HasValue && max.HasValue)
            {
                var span = max.Value - min.Value;
                var delta = span <= 0 ? Math.Max(step, 1) : span * 0.35;
                candidate = min.Value + delta + multiplier * Math.Max(step, span * 0.05);
            }
            else if (min.HasValue)
            {
                candidate = min.Value + multiplier * Math.Max(step, Math.Abs(min.Value) * 0.1 + 1);
            }
            else if (max.HasValue)
            {
                candidate = max.Value - multiplier * Math.Max(step, Math.Abs(max.Value) * 0.1 + 1);
            }
            else
            {
                candidate = 10 + multiplier * Math.Max(step, 1);
            }

            if (min.HasValue)
            {
                candidate = Math.Max(candidate, min.Value);
            }

            if (max.HasValue)
            {
                candidate = Math.Min(candidate, max.Value);
            }

            if (Math.Abs(candidate) < double.Epsilon)
            {
                candidate = multiplier * Math.Max(step, 1);
            }

            return candidate;
        }

        private static string FormatValueString(object? parsedValue, string originalText)
        {
            if (parsedValue == null)
            {
                return string.Empty;
            }

            return parsedValue switch
            {
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => parsedValue.ToString() ?? originalText
            };
        }

        private static bool TryParseDouble(string text, out double value)
        {
            if (double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            return double.TryParse(text, out value);
        }
    }
}
