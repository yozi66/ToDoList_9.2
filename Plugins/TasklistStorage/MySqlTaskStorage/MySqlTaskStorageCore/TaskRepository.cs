using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;

using MySql.Data.MySqlClient;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	public class TasklistSummary
	{
		public uint TasklistId;
		public string Name;
		public string ProjectName;	// may be null
		public DateTime SavedAt;	// UTC
		public string SavedBy;		// may be null
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// What we last loaded or saved, against which the next save is compared. 
	/// Must be kept for as long as the tasklist is open and not be modified.
	/// </summary>
	public class TasklistSession
	{
		public readonly uint TasklistId;
		public readonly ulong Revision;
		public readonly TasklistRecord Tasklist;

		// New tasks may be given IDs from Tasklist.NextUniqueId up to but excluding this
		internal readonly uint ReservedEnd;

		internal TasklistSession(uint tasklistId, ulong revision, TasklistRecord tasklist, uint reservedEnd)
		{
			TasklistId = tasklistId;
			Revision = revision;
			Tasklist = tasklist;
			ReservedEnd = reservedEnd;
		}
	}

	////////////////////////////////////////////////////////////////////////

	public class SaveResult
	{
		/// <summary>
		/// To be used for the next save if the application continues with what it had
		/// </summary>
		public TasklistSession Session;

		/// <summary>
		/// null unless the saved tasklist includes changes made by others. If the 
		/// application loads MergedSession.Tasklist then this must be used for the next save
		/// </summary>
		public TasklistSession MergedSession;

		public List<MergeConflict> Conflicts = new List<MergeConflict>();
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// All access to the tasklists in the database. 
	/// The tables must already exist, see SchemaManager.
	/// </summary>
	public class TaskRepository
	{
		// How many IDs to set aside for new tasks each time a tasklist is loaded,
		// so that people working at the same time do not use the same ones
		public const uint ReservedIds = 1000;

		private const int CommandTimeout = 300; // seconds
		private const int LockTimeout = 20;
		private const long MaxBatchSize = (1024 * 1024);

		private readonly MySqlConnection m_Connection;
		private readonly long m_BatchSize;

		// --------------------------------------------------------

		/// <param name="connection">Must be open, and not used by anything else in the meantime</param>
		public TaskRepository(MySqlConnection connection)
		{
			m_Connection = connection;

			try
			{
				// Never let the server silently truncate or alter a value
				Execute(string.Format(CultureInfo.InvariantCulture,
									  "SET SESSION sql_mode = 'STRICT_ALL_TABLES,NO_ENGINE_SUBSTITUTION', " +
									  "SESSION innodb_lock_wait_timeout = {0}", LockTimeout));

				using (var command = CreateCommand("SELECT @@max_allowed_packet"))
					m_BatchSize = Math.Min(MaxBatchSize, (Convert.ToInt64(command.ExecuteScalar()) / 4));
			}
			catch (Exception e)
			{
				throw TaskStorageException.From(e);
			}
		}

		public List<TasklistSummary> GetTasklists()
		{
			return InTransaction(() =>
			{
				var tasklists = new List<TasklistSummary>();

				using (var command = CreateCommand("SELECT TasklistId, Name, ProjectName, SavedAt, SavedBy FROM tdl_tasklists ORDER BY Name, TasklistId"))
				using (var reader = command.ExecuteReader())
				{
					while (reader.Read())
					{
						tasklists.Add(new TasklistSummary()
						{
							TasklistId = reader.GetUInt32(0),
							Name = reader.GetString(1),
							ProjectName = GetString(reader, 2),
							SavedAt = DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
							SavedBy = GetString(reader, 4),
						});
					}
				}

				return tasklists;
			});
		}

		public TasklistSession Load(uint tasklistId)
		{
			return InTransaction(() =>
			{
				var current = LockTasklist(tasklistId);
				var tasklist = ReadTasklist(tasklistId, current);

				Validate(tasklist);

				uint reservedEnd = checked(tasklist.NextUniqueId + ReservedIds);

				// Does not count as a change
				using (var command = CreateCommand("UPDATE tdl_tasklists SET NextUniqueId = @next WHERE TasklistId = @id"))
				{
					command.Parameters.AddWithValue("@next", reservedEnd);
					command.Parameters.AddWithValue("@id", tasklistId);
					command.ExecuteNonQuery();
				}

				return new TasklistSession(tasklistId, current.Revision, tasklist, reservedEnd);
			});
		}

		/// <summary>
		/// Saves a tasklist that is not yet in the database
		/// </summary>
		public SaveResult Create(string name, TasklistRecord tasklist, string savedBy)
		{
			Validate(tasklist);

			return InTransaction(() =>
			{
				uint tasklistId;
				uint reservedEnd = checked(tasklist.GetNextUniqueId() + ReservedIds);

				using (var command = CreateCommand("INSERT INTO tdl_tasklists (Name, Revision, HeaderXml, SavedAt) VALUES (@name, 0, '', UTC_TIMESTAMP(6))"))
				{
					command.Parameters.AddWithValue("@name", name);
					command.ExecuteNonQuery();

					tasklistId = checked((uint)command.LastInsertedId);
				}

				WriteTasks(tasklistId, TaskDiff.Compare(new TasklistRecord(), tasklist));
				WriteHeader(tasklistId, 1, tasklist.HeaderXml, reservedEnd, savedBy);

				return new SaveResult() { Session = new TasklistSession(tasklistId, 1, tasklist, reservedEnd) };
			});
		}

		/// <summary>
		/// Saves our changes since 'session', merging them with those made by others in the meantime
		/// </summary>
		public SaveResult Save(TasklistSession session, TasklistRecord ours, string savedBy)
		{
			Validate(ours);

			return InTransaction(() =>
			{
				var current = LockTasklist(session.TasklistId);
				var result = new SaveResult();

				var stored = session.Tasklist;
				var merged = ours;
				bool changedByOthers = false;

				if (current.Revision != session.Revision)
				{
					stored = ReadTasklist(session.TasklistId, current);

					Validate(stored);
					CheckTaskIds(session.Tasklist, ours, stored);

					var merge = TaskMerge.Merge(session.Tasklist, ours, stored);

					merged = merge.Tasklist;
					result.Conflicts = merge.Conflicts;

					Validate(merged);

					changedByOthers = (!TaskDiff.Compare(ours, merged).IsEmpty ||
									   !HeaderMerge.HasSameContent(ours.HeaderXml, merged.HeaderXml));
				}

				uint nextId = Math.Max(current.NextUniqueId, merged.GetNextUniqueId());
				uint reservedEnd = session.ReservedEnd;

				// Extend our range before it runs out, provided that no-one has reserved the next
				if ((current.NextUniqueId == reservedEnd) && (checked(ours.GetNextUniqueId() + (ReservedIds / 2)) > reservedEnd))
				{
					nextId = Math.Max(nextId, checked(ours.GetNextUniqueId() + ReservedIds));
					reservedEnd = nextId;
				}

				ulong revision = (current.Revision + 1);

				if (changedByOthers)
				{
					merged.NextUniqueId = nextId;
					nextId = checked(nextId + ReservedIds);

					result.MergedSession = new TasklistSession(session.TasklistId, revision, merged, nextId);

					// Unless the application loads the above it still won't have the others' 
					// changes, so the next save must not mistake them for having been undone. 
					// The old revision ensures that it will be merged again.
					result.Session = new TasklistSession(session.TasklistId, session.Revision, ours, reservedEnd);
				}
				else
				{
					result.Session = new TasklistSession(session.TasklistId, revision, ours, reservedEnd);
				}

				WriteTasks(session.TasklistId, TaskDiff.Compare(stored, changedByOthers ? merged : ours));
				WriteHeader(session.TasklistId, revision, merged.HeaderXml, nextId, savedBy);
				WriteConflicts(session.TasklistId, result.Conflicts, savedBy);

				return result;
			});
		}

		/// <summary>
		/// Replaces an existing tasklist with an unrelated one, discarding what was there
		/// </summary>
		public SaveResult Overwrite(uint tasklistId, TasklistRecord tasklist, string savedBy)
		{
			Validate(tasklist);

			return InTransaction(() =>
			{
				var current = LockTasklist(tasklistId);
				var stored = ReadTasklist(tasklistId, current);

				ulong revision = (current.Revision + 1);
				uint reservedEnd = checked(Math.Max(stored.GetNextUniqueId(), tasklist.GetNextUniqueId()) + ReservedIds);

				WriteTasks(tasklistId, TaskDiff.Compare(stored, tasklist));
				WriteHeader(tasklistId, revision, tasklist.HeaderXml, reservedEnd, savedBy);

				return new SaveResult() { Session = new TasklistSession(tasklistId, revision, tasklist, reservedEnd) };
			});
		}

		// --------------------------------------------------------

		private class TasklistRow
		{
			public ulong Revision;
			public uint NextUniqueId;
			public string HeaderXml;
		}

		// Everyone who changes any part of a tasklist must do this first
		private TasklistRow LockTasklist(uint tasklistId)
		{
			using (var command = CreateCommand("SELECT Revision, NextUniqueId, HeaderXml FROM tdl_tasklists WHERE TasklistId = @id FOR UPDATE"))
			{
				command.Parameters.AddWithValue("@id", tasklistId);

				using (var reader = command.ExecuteReader())
				{
					if (!reader.Read())
						throw new TaskStorageException(TaskStorageError.TasklistNotFound, "The tasklist no longer exists");

					return new TasklistRow()
					{
						Revision = reader.GetUInt64(0),
						NextUniqueId = reader.GetUInt32(1),
						HeaderXml = reader.GetString(2),
					};
				}
			}
		}

		// --------------------------------------------------------
		// Reading

		private static readonly Dictionary<TaskField, string> ColumnNames = new Dictionary<TaskField, string>()
		{
			{ TaskField.Title,			"Title" },
			{ TaskField.Status,			"Status" },
			{ TaskField.AllocatedBy,	"AllocatedBy" },
			{ TaskField.CreatedBy,		"CreatedBy" },
			{ TaskField.LastModBy,		"LastModBy" },
			{ TaskField.Version,		"VersionText" },
			{ TaskField.ExternalId,		"ExternalId" },
			{ TaskField.Icon,			"Icon" },
			{ TaskField.Priority,		"Priority" },
			{ TaskField.Risk,			"Risk" },
			{ TaskField.PercentDone,	"PercentDone" },
			{ TaskField.Flag,			"Flag" },
			{ TaskField.Lock,			"Locked" },
			{ TaskField.Color,			"Color" },
			{ TaskField.Cost,			"Cost" },
			{ TaskField.TimeEstimate,	"TimeEstimate" },
			{ TaskField.TimeEstUnits,	"TimeEstUnits" },
			{ TaskField.TimeSpent,		"TimeSpent" },
			{ TaskField.TimeSpentUnits,	"TimeSpentUnits" },
			{ TaskField.StartDate,		"StartDate" },
			{ TaskField.DueDate,		"DueDate" },
			{ TaskField.DoneDate,		"DoneDate" },
			{ TaskField.CreationDate,	"CreationDate" },
			{ TaskField.LastMod,		"LastMod" },
			{ TaskField.CommentsType,	"CommentsType" },
			{ TaskField.Comments,		"Comments" },
			{ TaskField.CustomComments,	"CustomComments" },
		};

		private static readonly string[] FixedColumns = new[]
		{
			"TaskId", "ParentTaskId", "SiblingIndex", "RefTaskId", "RecurrenceXml", "ExtraXml", "CostIsRate"
		};

		private const int CostIsRateColumn = 6;

		private static readonly string[] TaskColumns = 
			FixedColumns.Concat(TaskField.All.Select(f => ColumnNames[f])).ToArray();

		private TasklistRecord ReadTasklist(uint tasklistId, TasklistRow row)
		{
			var tasklist = new TasklistRecord()
			{
				HeaderXml = row.HeaderXml,
				NextUniqueId = row.NextUniqueId,
			};

			var tasks = new Dictionary<uint, TaskRecord>();

			ReadRows("tdl_tasks", string.Join(", ", TaskColumns), "TaskId", tasklistId, reader =>
			{
				var task = ReadTask(reader);

				tasks.Add(task.TaskId, task);
				tasklist.Tasks.Add(task);
			});

			tasklist.NextUniqueId = tasklist.GetNextUniqueId();

			ReadRows("tdl_task_values", "TaskId, Kind, Value", "TaskId, Kind, Pos", tasklistId, reader =>
			{
				var kind = (TaskListKind)Enum.Parse(typeof(TaskListKind), reader.GetString(1), true);

				tasks[reader.GetUInt32(0)].GetList(kind).Add(reader.GetString(2));
			});

			ReadRows("tdl_task_dependencies", "TaskId, DependsOn, LeadInDays", "TaskId, Pos", tasklistId, reader =>
			{
				tasks[reader.GetUInt32(0)].Dependencies.Add(new TaskDependency()
				{
					DependsOn = reader.GetString(1),
					LeadInDays = (reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2)),
				});
			});

			ReadRows("tdl_task_custom_values", "TaskId, AttribId, Value", "TaskId, AttribId", tasklistId, reader =>
			{
				tasks[reader.GetUInt32(0)].CustomValues.Add(reader.GetString(1), reader.GetString(2));
			});

			return tasklist;
		}

		private void ReadRows(string table, string columns, string order, uint tasklistId, Action<MySqlDataReader> action)
		{
			using (var command = CreateCommand(string.Format("SELECT {0} FROM {1} WHERE TasklistId = @id ORDER BY {2}", columns, table, order)))
			{
				command.Parameters.AddWithValue("@id", tasklistId);

				using (var reader = command.ExecuteReader())
				{
					while (reader.Read())
						action(reader);
				}
			}
		}

		private static TaskRecord ReadTask(MySqlDataReader reader)
		{
			var task = new TaskRecord()
			{
				TaskId = reader.GetUInt32(0),
				ParentTaskId = GetId(reader, 1),
				SiblingIndex = reader.GetInt32(2),
				RefTaskId = GetId(reader, 3),
				RecurrenceXml = GetString(reader, 4),
				ExtraXml = GetString(reader, 5),
			};

			int column = FixedColumns.Length;

			foreach (var field in TaskField.All)
			{
				if (!reader.IsDBNull(column))
					task.Fields.Add(field, ReadValue(reader, column, field.Type));

				column++;
			}

			return task;
		}

		private static object ReadValue(MySqlDataReader reader, int column, FieldType type)
		{
			switch (type)
			{
			case FieldType.Text:
				return reader.GetString(column);

			case FieldType.Integer:
				return reader.GetInt64(column);

			case FieldType.Number:
				return reader.GetDouble(column);

			case FieldType.Date:
				return reader.GetDateTime(column);

			case FieldType.Cost:
				return new CostValue(reader.GetDouble(column), 
									 !reader.IsDBNull(CostIsRateColumn) && (reader.GetInt32(CostIsRateColumn) != 0));

			case FieldType.Binary:
				return (byte[])reader.GetValue(column);
			}

			throw new InvalidOperationException("Unknown field type");
		}

		private static string GetString(MySqlDataReader reader, int column)
		{
			return (reader.IsDBNull(column) ? null : reader.GetString(column));
		}

		// Other programs may write zero rather than NULL
		private static uint? GetId(MySqlDataReader reader, int column)
		{
			if (reader.IsDBNull(column) || (reader.GetUInt32(column) == 0))
				return null;

			return reader.GetUInt32(column);
		}

		// --------------------------------------------------------
		// Writing

		private void WriteTasks(uint tasklistId, TaskDiff diff)
		{
			DeleteRows("tdl_tasks", tasklistId, diff.Deleted);

			// It's simplest to replace all the lists of a changed task
			var changedIds = diff.Changed.Select(t => t.TaskId).ToList();

			DeleteRows("tdl_task_values", tasklistId, changedIds);
			DeleteRows("tdl_task_dependencies", tasklistId, changedIds);
			DeleteRows("tdl_task_custom_values", tasklistId, changedIds);

			WriteTaskRows(tasklistId, diff.Added, false);
			WriteTaskRows(tasklistId, diff.Changed, true);
			WriteTaskLists(tasklistId, diff.Added.Concat(diff.Changed));
			WritePositions(tasklistId, diff.Moved);
		}

		private void WriteTaskRows(uint tasklistId, IEnumerable<TaskRecord> tasks, bool replace)
		{
			var insert = CreateInsert("tdl_tasks", replace, TaskColumns);

			foreach (var task in tasks)
			{
				object cost;
				task.Fields.TryGetValue(TaskField.Cost, out cost);

				var values = new List<object>()
				{
					tasklistId, task.TaskId, task.ParentTaskId, task.SiblingIndex, task.RefTaskId, 
					task.RecurrenceXml, task.ExtraXml, 
					((cost == null) ? (object)null : (((CostValue)cost).IsRate ? 1 : 0)),
				};

				foreach (var field in TaskField.All)
				{
					object value;
					task.Fields.TryGetValue(field, out value);

					values.Add((value is CostValue) ? ((CostValue)value).Amount : value);
				}

				insert.Add(values.ToArray());
			}

			insert.Flush();
		}

		private void WriteTaskLists(uint tasklistId, IEnumerable<TaskRecord> tasks)
		{
			var values = CreateInsert("tdl_task_values", false, "TaskId", "Kind", "Pos", "Value");
			var dependencies = CreateInsert("tdl_task_dependencies", false, "TaskId", "Pos", "DependsOn", "LeadInDays");
			var custom = CreateInsert("tdl_task_custom_values", false, "TaskId", "AttribId", "Value");

			foreach (var task in tasks)
			{
				foreach (TaskListKind kind in Enum.GetValues(typeof(TaskListKind)))
				{
					var list = task.GetList(kind);

					for (int pos = 0; pos < list.Count; pos++)
						values.Add(tasklistId, task.TaskId, kind.ToString().ToLowerInvariant(), pos, list[pos]);
				}

				for (int pos = 0; pos < task.Dependencies.Count; pos++)
					dependencies.Add(tasklistId, task.TaskId, pos, task.Dependencies[pos].DependsOn, task.Dependencies[pos].LeadInDays);

				foreach (var value in task.CustomValues)
					custom.Add(tasklistId, task.TaskId, value.Key, value.Value);
			}

			values.Flush();
			dependencies.Flush();
			custom.Flush();
		}

		// Inserting a task at the top moves all those below it, so do many at once
		private void WritePositions(uint tasklistId, List<TaskRecord> tasks)
		{
			foreach (var batch in GetBatches(tasks))
			{
				var rows = batch.Select((t, i) => string.Format(CultureInfo.InvariantCulture,
					((i == 0) ? "SELECT {0} AS Id, {1} AS Parent, {2} AS Position" : "SELECT {0}, {1}, {2}"),
					t.TaskId, 
					(t.ParentTaskId.HasValue ? t.ParentTaskId.Value.ToString(CultureInfo.InvariantCulture) : "NULL"), 
					t.SiblingIndex));

				Execute(string.Format(CultureInfo.InvariantCulture,
									  "UPDATE tdl_tasks t JOIN ({0}) p ON t.TaskId = p.Id " +
									  "SET t.ParentTaskId = p.Parent, t.SiblingIndex = p.Position WHERE t.TasklistId = {1}",
									  string.Join(" UNION ALL ", rows), tasklistId));
			}
		}

		private void DeleteRows(string table, uint tasklistId, List<uint> taskIds)
		{
			foreach (var batch in GetBatches(taskIds))
			{
				Execute(string.Format(CultureInfo.InvariantCulture,
									  "DELETE FROM {0} WHERE TasklistId = {1} AND TaskId IN ({2})",
									  table, tasklistId, string.Join(",", batch)));
			}
		}

		private void WriteHeader(uint tasklistId, ulong revision, string headerXml, uint nextUniqueId, string savedBy)
		{
			var header = TaskXmlSchema.Parse(headerXml).Root;
			object lastMod;

			TaskField.LastMod.TryParse((string)header.Attribute(TaskField.LastMod.XmlName) ?? "", out lastMod);

			using (var command = CreateCommand(@"UPDATE tdl_tasklists SET Revision = @revision, ProjectName = @project, 
												 FileFormat = @format, FileVersion = @version, NextUniqueId = @next, LastMod = @lastMod, 
												 HeaderXml = @header, SavedAt = UTC_TIMESTAMP(6), SavedBy = @savedBy WHERE TasklistId = @id"))
			{
				command.Parameters.AddWithValue("@revision", revision);
				command.Parameters.AddWithValue("@project", (object)(string)header.Attribute("PROJECTNAME") ?? DBNull.Value);
				command.Parameters.AddWithValue("@format", ParseNumber((string)header.Attribute("FILEFORMAT")));
				command.Parameters.AddWithValue("@version", ParseNumber((string)header.Attribute("FILEVERSION")));
				command.Parameters.AddWithValue("@next", nextUniqueId);
				command.Parameters.AddWithValue("@lastMod", lastMod ?? DBNull.Value);
				command.Parameters.AddWithValue("@header", headerXml);
				command.Parameters.AddWithValue("@savedBy", (object)savedBy ?? DBNull.Value);
				command.Parameters.AddWithValue("@id", tasklistId);
				command.ExecuteNonQuery();
			}
		}

		private static object ParseNumber(string text)
		{
			uint number;

			if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number))
				return number;

			return DBNull.Value;
		}

		private void WriteConflicts(uint tasklistId, List<MergeConflict> conflicts, string savedBy)
		{
			var insert = CreateInsert("tdl_conflicts", false, "TaskId", "Kind", "Field", "LostValue", "LostFormat", "LostModBy", "SavedBy", "SavedAt");
			var now = DateTime.UtcNow;

			foreach (var conflict in conflicts)
			{
				if (conflict.Kind == MergeConflictKind.KeptBoth) // Nothing was lost
					continue;

				insert.Add(tasklistId, conflict.TaskId, conflict.Kind.ToString().ToLowerInvariant(), conflict.Field, 
						   conflict.LostValue, conflict.LostFormat, conflict.LostModBy, savedBy, now);
			}

			insert.Flush();
		}

		// --------------------------------------------------------
		// Checks

		private static void Validate(TasklistRecord tasklist)
		{
			tasklist.GetOrderedTasks();
		}

		// If someone adds more tasks than have been reserved for them then the IDs may 
		// coincide with someone else's, and merging would turn two tasks into one.
		// However, if the connection was lost whilst saving then it may be our own task
		private static void CheckTaskIds(TasklistRecord original, TasklistRecord ours, TasklistRecord stored)
		{
			var known = new HashSet<uint>(original.Tasks.Select(t => t.TaskId));
			var theirs = stored.Tasks.ToDictionary(t => t.TaskId);

			foreach (var task in ours.Tasks)
			{
				TaskRecord other;

				if (known.Contains(task.TaskId) || !theirs.TryGetValue(task.TaskId, out other))
					continue;

				if (!TaskDiff.HasSameValue(TaskField.CreationDate, task, other) ||
					!TaskDiff.HasSameValue(TaskField.CreatedBy, task, other))
				{
					throw new TaskStorageException(TaskStorageError.TaskIdCollision,
												   string.Format("The new task '{0}' has the same ID ({1}) as '{2}' which someone else has added",
																 task.GetText(TaskField.Title), task.TaskId, other.GetText(TaskField.Title)));
				}
			}
		}

		// --------------------------------------------------------
		// Helpers

		private T InTransaction<T>(Func<T> action)
		{
			MySqlTransaction transaction = null;

			try
			{
				transaction = m_Connection.BeginTransaction(IsolationLevel.RepeatableRead);

				var result = action();

				transaction.Commit();
				return result;
			}
			catch (Exception e)
			{
				if (transaction != null)
				{
					try
					{
						transaction.Rollback();
					}
					catch (Exception)
					{
						// The server does this itself once the connection has gone
						m_Connection.Close();
					}
				}

				if ((e is TaskStorageException) || (e is TasklistFormatException))
					throw;

				throw TaskStorageException.From(e);
			}
		}

		private MySqlCommand CreateCommand(string sql)
		{
			return new MySqlCommand(sql, m_Connection) { CommandTimeout = CommandTimeout };
		}

		private void Execute(string sql)
		{
			using (var command = CreateCommand(sql))
				command.ExecuteNonQuery();
		}

		private BatchInsert CreateInsert(string table, bool replace, params string[] columns)
		{
			return new BatchInsert(CreateCommand, table, new[] { "TasklistId" }.Concat(columns).ToArray(), replace, m_BatchSize);
		}

		private static IEnumerable<List<T>> GetBatches<T>(List<T> items)
		{
			const int BatchSize = 500;

			for (int start = 0; start < items.Count; start += BatchSize)
				yield return items.GetRange(start, Math.Min(BatchSize, (items.Count - start)));
		}
	}
}
