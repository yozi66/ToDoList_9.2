using System;
using System.Collections.Generic;
using System.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// The least that must be written to turn one version of a tasklist into another
	/// </summary>
	public class TaskDiff
	{
		public readonly List<TaskRecord> Added = new List<TaskRecord>();
		public readonly List<TaskRecord> Changed = new List<TaskRecord>();	// May also have moved
		public readonly List<TaskRecord> Moved = new List<TaskRecord>();	// Parent or position only
		public readonly List<uint> Deleted = new List<uint>();

		public bool IsEmpty
		{
			get { return ((Added.Count + Changed.Count + Moved.Count + Deleted.Count) == 0); }
		}

		// --------------------------------------------------------

		public static TaskDiff Compare(TasklistRecord before, TasklistRecord after)
		{
			var diff = new TaskDiff();
			var remaining = before.Tasks.ToDictionary(t => t.TaskId);

			foreach (var task in after.Tasks)
			{
				TaskRecord previous;

				if (!remaining.TryGetValue(task.TaskId, out previous))
				{
					diff.Added.Add(task);
					continue;
				}

				remaining.Remove(task.TaskId);

				if (!HasSameContent(previous, task))
					diff.Changed.Add(task);
				else if ((previous.ParentTaskId != task.ParentTaskId) || (previous.SiblingIndex != task.SiblingIndex))
					diff.Moved.Add(task);
			}

			diff.Deleted.AddRange(remaining.Keys);
			return diff;
		}

		/// <summary>
		/// Compares everything except for the task's place in the hierarchy
		/// </summary>
		public static bool HasSameContent(TaskRecord a, TaskRecord b, params TaskField[] ignore)
		{
			return ((a.RefTaskId == b.RefTaskId) &&
					(a.RecurrenceXml == b.RecurrenceXml) &&
					(a.ExtraXml == b.ExtraXml) &&
					TaskField.All.All(f => (ignore.Contains(f) || HasSameValue(f, a, b))) &&
					a.People.SequenceEqual(b.People) &&
					a.Categories.SequenceEqual(b.Categories) &&
					a.Tags.SequenceEqual(b.Tags) &&
					a.FileLinks.SequenceEqual(b.FileLinks) &&
					a.Dependencies.Select(d => Tuple.Create(d.DependsOn, d.LeadInDays))
						.SequenceEqual(b.Dependencies.Select(d => Tuple.Create(d.DependsOn, d.LeadInDays))) &&
					(a.CustomValues.Count == b.CustomValues.Count) &&
					a.CustomValues.All(c => HasSameCustomValue(b, c.Key, c.Value)));
		}

		public static bool HasSameValue(TaskField field, TaskRecord a, TaskRecord b)
		{
			return (a.GetText(field) == b.GetText(field));
		}

		private static bool HasSameCustomValue(TaskRecord task, string id, string value)
		{
			string other;

			return (task.CustomValues.TryGetValue(id, out other) && (other == value));
		}
	}
}
