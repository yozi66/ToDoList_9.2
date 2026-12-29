using System;
using System.Collections.Generic;
using System.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	public enum TaskListKind // Repeating text attributes
	{
		Person,
		Category,
		Tag,
		FileLink,
	}

	////////////////////////////////////////////////////////////////////////

	public class TaskDependency
	{
		public string DependsOn = string.Empty; // Task ID or link to a task in another tasklist
		public int? LeadInDays;
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// One task, as stored in the database
	/// </summary>
	public class TaskRecord
	{
		public uint TaskId;
		public uint? ParentTaskId;	// null for top-level tasks
		public int SiblingIndex;	// zero-based
		public uint? RefTaskId;		// null unless the task is a reference to another

		// Only holds those fields that were present in the XML
		public readonly Dictionary<TaskField, object> Fields = new Dictionary<TaskField, object>();

		public readonly List<string> People = new List<string>();
		public readonly List<string> Categories = new List<string>();
		public readonly List<string> Tags = new List<string>();
		public readonly List<string> FileLinks = new List<string>();

		public readonly List<TaskDependency> Dependencies = new List<TaskDependency>();

		// Custom attribute ID -> value
		public readonly Dictionary<string, string> CustomValues = new Dictionary<string, string>(StringComparer.Ordinal);

		public string RecurrenceXml;	// <RECURRENCE> element, or null
		public string ExtraXml;			// <TASK> element holding everything not recognised, or null

		// --------------------------------------------------------

		public List<string> GetList(TaskListKind kind)
		{
			switch (kind)
			{
			case TaskListKind.Person:	return People;
			case TaskListKind.Category:	return Categories;
			case TaskListKind.Tag:		return Tags;
			case TaskListKind.FileLink:	return FileLinks;
			}

			throw new ArgumentOutOfRangeException("kind");
		}

		public string GetText(TaskField field)
		{
			object value;

			return (Fields.TryGetValue(field, out value) ? field.Format(value) : null);
		}
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// One tasklist, as stored in the database
	/// </summary>
	public class TasklistRecord
	{
		public string HeaderXml; // The entire document minus its tasks
		public uint NextUniqueId = 1;

		// Parents always precede their subtasks when read from XML
		public readonly List<TaskRecord> Tasks = new List<TaskRecord>();

		// --------------------------------------------------------

		/// <summary>
		/// The next ID that may safely be given to a new task
		/// </summary>
		public uint GetNextUniqueId()
		{
			uint nextId = Math.Max(1, NextUniqueId);

			foreach (var task in Tasks)
				nextId = Math.Max(nextId, checked(task.TaskId + 1));

			return nextId;
		}

		/// <summary>
		/// Returns all tasks with parents before their subtasks and siblings in order.
		/// Throws if any task could not be reached, rather than losing it silently
		/// </summary>
		public List<TaskRecord> GetOrderedTasks()
		{
			var taskIds = new HashSet<uint>();

			foreach (var task in Tasks)
			{
				if (task.TaskId == 0)
					throw new TasklistFormatException(TasklistFormatError.InvalidTaskId, "A task has no valid ID");

				if (!taskIds.Add(task.TaskId))
				{
					throw new TasklistFormatException(TasklistFormatError.DuplicateTaskId,
													  string.Format("More than one task has the ID {0}", task.TaskId));
				}
			}

			var subtasks = Tasks.ToLookup(t => t.ParentTaskId ?? 0);
			var ordered = new List<TaskRecord>(Tasks.Count);
			var pending = new Queue<uint>();

			pending.Enqueue(0);

			while (pending.Count > 0)
			{
				foreach (var task in subtasks[pending.Dequeue()].OrderBy(t => t.SiblingIndex).ThenBy(t => t.TaskId))
				{
					ordered.Add(task);
					pending.Enqueue(task.TaskId);
				}
			}

			if (ordered.Count != Tasks.Count)
			{
				throw new TasklistFormatException(TasklistFormatError.BrokenHierarchy,
												  string.Format("{0} task(s) have a missing or circular parent", 
																(Tasks.Count - ordered.Count)));
			}

			return ordered;
		}
	}

	////////////////////////////////////////////////////////////////////////

	public enum TasklistFormatError
	{
		NotATasklist,
		Encrypted,
		InvalidTaskId,
		DuplicateTaskId,
		BrokenHierarchy,
	}

	public class TasklistFormatException : Exception
	{
		public readonly TasklistFormatError Error;

		public TasklistFormatException(TasklistFormatError error, string message, Exception inner = null) 
			: base(message, inner)
		{
			Error = error;
		}
	}
}
