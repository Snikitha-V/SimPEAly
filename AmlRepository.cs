using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SimPEAly
{
	/// <summary>
	/// Thread-safe in-memory representation of an AML manifest with helper methods
	/// for retrieving and mutating OPC UA items.
	/// </summary>
	public sealed class AmlRepository
	{
		private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
		private readonly Dictionary<string, AmlOpcUaItem> _items;

		private AmlRepository(string sourcePath, IEnumerable<AmlOpcUaItem> items)
		{
			SourcePath = sourcePath;
			_items = items
				.Where(item => !string.IsNullOrWhiteSpace(item.Identifier))
				.ToDictionary(item => item.Identifier, item => item, StringComparer.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Absolute path to the AML manifest this repository was created from.
		/// </summary>
		public string SourcePath { get; }

		/// <summary>
		/// Creates a repository by parsing the supplied AML manifest file.
		/// </summary>
		public static AmlRepository Load(string manifestPath)
		{
			var absolutePath = Path.GetFullPath(manifestPath);
			var items = AmlParser.Parse(absolutePath);
			return new AmlRepository(absolutePath, items);
		}

		/// <summary>
		/// Returns a defensive copy of all items currently tracked.
		/// </summary>
		public IReadOnlyCollection<AmlOpcUaItem> GetItems()
		{
			_lock.EnterReadLock();
			try
			{
				return _items.Values.Select(item => item.Clone()).ToList();
			}
			finally
			{
				_lock.ExitReadLock();
			}
		}

		/// <summary>
		/// Looks up an item by identifier.
		/// </summary>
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

		/// <summary>
		/// Attempts to mutate the value of an item, honouring access rules. All returned
		/// instances are clones to guarantee immutability outside the repository.
		/// </summary>
		public bool TryUpdateValue(
			string identifier,
			string newValue,
			out AmlOpcUaItem? updatedItem,
			out string? previousValue,
			out string? error)
		{
			if (identifier is null)
			{
				throw new ArgumentNullException(nameof(identifier));
			}

			updatedItem = null;
			previousValue = null;
			error = null;

			_lock.EnterWriteLock();
			try
			{
				if (!_items.TryGetValue(identifier, out var existing))
				{
					error = "not_found";
					return false;
				}

				if (!existing.HasWriteAccess())
				{
					error = "forbidden";
					return false;
				}

				previousValue = existing.Value;
				existing.SetValue(newValue);
				updatedItem = existing.Clone();
				return true;
			}
			finally
			{
				_lock.ExitWriteLock();
			}
		}

		/// <summary>
		/// Returns a snapshot dictionary keyed by identifier, cloning each entry.
		/// </summary>
		public IReadOnlyDictionary<string, AmlOpcUaItem> SnapshotMetadata()
		{
			_lock.EnterReadLock();
			try
			{
				return _items.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.OrdinalIgnoreCase);
			}
			finally
			{
				_lock.ExitReadLock();
			}
		}

		/// <summary>
		/// Builds an <see cref="MtpModel"/> representation using the currently tracked items.
		/// </summary>
		public MtpModel BuildMtpModel()
		{
			_lock.EnterReadLock();
			try
			{
				return MtpModel.FromItems(_items.Values);
			}
			finally
			{
				_lock.ExitReadLock();
			}
		}
	}
}
