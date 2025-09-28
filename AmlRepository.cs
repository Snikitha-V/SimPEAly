using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace SimPEAly
{
    /// <summary>
    /// Centralised AutomationML repository that keeps the loaded document in-memory,
    /// supports concurrent read/write access, enforces Access flags, and persists
    /// modifications back to disk.
    /// </summary>
    public class AmlRepository
    {
        private readonly string _filePath;
        private XDocument _document;
        private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.SupportsRecursion);
        private readonly Dictionary<string, XElement> _itemElements = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AmlOpcUaItem> _items = new(StringComparer.OrdinalIgnoreCase);
        private readonly XNamespace _ns;

        private AmlRepository(string filePath, XDocument document, IEnumerable<AmlOpcUaItem> items)
        {
            _filePath = filePath;
            _document = document;
            _ns = document.Root?.Name.Namespace ?? XNamespace.None;

            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Identifier))
                    continue;

                _items[item.Identifier] = item;
            }

            IndexExternalInterfaces();
        }

        public static AmlRepository Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("AML file path cannot be null or empty.", nameof(filePath));

            if (!File.Exists(filePath))
                throw new FileNotFoundException($"AML file not found: {filePath}");

            var document = XDocument.Load(filePath);
            var items = AmlParser.Parse(document);
            return new AmlRepository(filePath, document, items);
        }

        /// <summary>
        /// Creates an empty in-memory repository (used as fallback when a corrupt AML file is encountered).
        /// Persists a minimal AML skeleton to the target path if it does not exist.
        /// </summary>
        public static AmlRepository CreateEmpty(string filePath)
        {
            var skeleton = new XDocument(
                new XElement("AutomationML",
                    new XElement("InstanceHierarchy", new XAttribute("Name", "Empty"))
                )
            );
            try
            {
                // Only write if path missing or zero length to avoid overwriting original corrupt file.
                if (!File.Exists(filePath) || new FileInfo(filePath).Length == 0)
                {
                    skeleton.Save(filePath);
                }
            }
            catch
            {
                // Ignore IO errors; operate purely in-memory
            }
            return new AmlRepository(filePath, skeleton, Array.Empty<AmlOpcUaItem>());
        }

        public IReadOnlyCollection<AmlOpcUaItem> GetItems()
        {
            _lock.EnterReadLock();
            try
            {
                return _items.Values.Select(static i => i.Clone()).ToArray();
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

        public int GetItemCount()
        {
            _lock.EnterReadLock();
            try
            {
                return _items.Count;
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

        public int GetWritableCount()
        {
            _lock.EnterReadLock();
            try
            {
                return _items.Values.Count(static item => item.HasWriteAccess());
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

        public bool TryGetItem(string identifier, out AmlOpcUaItem? item)
        {
            _lock.EnterReadLock();
            try
            {
                if (_items.TryGetValue(identifier, out var existing))
                {
                    item = existing.Clone();
                    return true;
                }

                item = null;
                return false;
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

        public bool TryUpdateValue(string identifier, string newValue, out AmlOpcUaItem? updatedItem, out string? previousValue, out string? error)
        {
            updatedItem = null;
            previousValue = null;
            error = null;

            _lock.EnterUpgradeableReadLock();
            try
            {
                if (!_items.TryGetValue(identifier, out var item))
                {
                    error = "not_found";
                    return false;
                }

                if (!item.HasWriteAccess())
                {
                    error = "forbidden";
                    return false;
                }

                if (!_itemElements.TryGetValue(identifier, out var element))
                {
                    error = "missing_element";
                    return false;
                }

                previousValue = item.Value;
                item.Value = newValue;
                item.Timestamp = DateTime.UtcNow;

                WriteValueToElement(element, newValue);

                _lock.EnterWriteLock();
                try
                {
                    _items[identifier] = item;
                    SaveDocument();
                }
                finally
                {
                    _lock.ExitWriteLock();
                }

                updatedItem = item.Clone();
                return true;
            }
            finally
            {
                _lock.ExitUpgradeableReadLock();
            }
        }

        /// <summary>
        /// Replaces the repository contents with a newly uploaded AML/MTP file.
        /// Returns the parsed items (cloned) so the caller can respond to the client.
        /// Thread-safe (write lock) and re-indexes external interfaces.
        /// </summary>
        public IReadOnlyCollection<AmlOpcUaItem> ReplaceWithUploaded(string tempFilePath)
        {
            if (string.IsNullOrWhiteSpace(tempFilePath) || !File.Exists(tempFilePath))
                throw new FileNotFoundException("Uploaded AML file not found", tempFilePath);

            var newDoc = XDocument.Load(tempFilePath);
            var parsed = AmlParser.Parse(newDoc);

            _lock.EnterWriteLock();
            try
            {
                _document = newDoc;
                _itemElements.Clear();
                _items.Clear();
                foreach (var item in parsed)
                {
                    if (!string.IsNullOrWhiteSpace(item.Identifier))
                        _items[item.Identifier] = item;
                }
                // Rebuild namespace based on new document root
                // _ns is readonly to external references but we rely on _document's root namespace in helpers.
                // Re-index external interfaces to enrich metadata.
                IndexExternalInterfaces();
                return _items.Values.Select(i => i.Clone()).ToArray();
            }
            finally
            {
                _lock.ExitWriteLock();
            }
        }

        private void SaveDocument()
        {
            using var stream = File.Open(_filePath, FileMode.Create, FileAccess.Write, FileShare.Read);
            _document.Save(stream);
        }

        private void IndexExternalInterfaces()
        {
            _itemElements.Clear();

            foreach (var ext in Descendants("ExternalInterface"))
            {
                var refPath = ext.Attribute("RefBaseClassPath")?.Value ?? string.Empty;
                if (!refPath.Contains("OPCUAItem", StringComparison.OrdinalIgnoreCase))
                    continue;

                var identifier = ReadAttributeValue(ext, "Identifier")
                                 ?? ext.Attribute("Name")?.Value
                                 ?? string.Empty;

                if (string.IsNullOrWhiteSpace(identifier))
                    continue;

                _itemElements[identifier] = ext;

                if (_items.TryGetValue(identifier, out var item))
                {
                    item.Description = ReadAttributeValue(ext, "Description") ?? item.Description;
                    item.Namespace = string.IsNullOrWhiteSpace(item.Namespace)
                        ? ext.Attribute("Namespace")?.Value ?? item.Namespace
                        : item.Namespace;
                    item.PerformanceTag = ReadAttributeValue(ext, "PerformanceTag") ?? item.PerformanceTag;
                }
            }
        }

        private void WriteValueToElement(XElement externalInterface, string newValue)
        {
            var attributeElement = FindOrCreateAttribute(externalInterface, "Value");
            var valueElement = Element(attributeElement, "Value");
            if (valueElement == null)
            {
                valueElement = _ns == XNamespace.None
                    ? new XElement("Value")
                    : new XElement(_ns + "Value");
                attributeElement.Add(valueElement);
            }

            valueElement.Value = newValue;
        }

        private XElement FindOrCreateAttribute(XElement parent, string name)
        {
            var attribute = Elements(parent, "Attribute")
                .FirstOrDefault(a => string.Equals(a.Attribute("Name")?.Value, name, StringComparison.OrdinalIgnoreCase));

            if (attribute != null)
                return attribute;

            attribute = _ns == XNamespace.None
                ? new XElement("Attribute", new XAttribute("Name", name))
                : new XElement(_ns + "Attribute", new XAttribute("Name", name));

            parent.Add(attribute);
            return attribute;
        }

        private string? ReadAttributeValue(XElement parent, string attributeName)
        {
            var attributeElement = Elements(parent, "Attribute")
                .FirstOrDefault(a => string.Equals(a.Attribute("Name")?.Value, attributeName, StringComparison.OrdinalIgnoreCase));

            if (attributeElement == null)
                return null;

            var value = Element(attributeElement, "Value")?.Value
                        ?? attributeElement.Attribute("Value")?.Value;

            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private IEnumerable<XElement> Elements(XElement parent, string localName)
        {
            if (_ns == XNamespace.None)
                return parent.Elements(localName);

            return parent.Elements(_ns + localName);
        }

        private XElement? Element(XElement parent, string localName)
        {
            if (_ns == XNamespace.None)
                return parent.Element(localName);

            return parent.Element(_ns + localName);
        }

        private IEnumerable<XElement> Descendants(string localName)
        {
            if (_ns == XNamespace.None)
                return _document.Descendants(localName);

            return _document.Descendants(_ns + localName);
        }
    }
}
