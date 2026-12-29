using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	public enum MergeConflictKind
	{
		Overwritten,	// Our value was kept and theirs was not
		Appended,		// Their text was added to the end of ours but without its formatting
		KeptBoth,		// Both versions of a passage of text were kept. Nothing was lost
	}

	////////////////////////////////////////////////////////////////////////

	public class MergeConflict
	{
		public readonly MergeConflictKind Kind;
		public readonly uint? TaskId;		// null for tasklist attributes
		public readonly string Field;		// XML name
		public readonly string LostValue;	// null if nothing was lost
		public readonly string LostFormat;	// Comments only
		public readonly string LostModBy;	// null if unknown

		public MergeConflict(MergeConflictKind kind, TaskRecord theirs, string field, string lostValue, string lostFormat = null)
		{
			Kind = kind;
			Field = field;
			LostValue = lostValue;
			LostFormat = lostFormat;

			if (theirs != null)
			{
				TaskId = theirs.TaskId;
				LostModBy = theirs.GetText(TaskField.LastModBy);
			}
		}

		public MergeConflict(uint taskId, string field, string lostValue)
			: this(MergeConflictKind.Overwritten, null, field, lostValue)
		{
			TaskId = taskId;
		}
	}

	////////////////////////////////////////////////////////////////////////

	public class MergeResult
	{
		public TasklistRecord Tasklist;
		public readonly List<MergeConflict> Conflicts = new List<MergeConflict>();
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// Three-way merge of a tasklist, attribute by attribute.
	/// 
	/// 'original' is what we last loaded or saved, 'ours' is what is now being 
	/// saved, and 'theirs' is what others have since saved to the database.
	/// If both have changed the same attribute then ours is kept and theirs is
	/// reported as a conflict, except for comments which are merged.
	/// 
	/// None of the inputs are modified, but the result may share values with them.
	/// </summary>
	public class TaskMerge
	{
		private readonly Dictionary<uint, TaskRecord> m_Original, m_Ours, m_Theirs;
		private readonly Dictionary<uint, TaskRecord> m_Merged = new Dictionary<uint, TaskRecord>();
		private readonly List<MergeConflict> m_Conflicts;

		// Attributes which only make sense together
		private static readonly TaskField[][] FieldGroups = GetFieldGroups();

		private static TaskField[][] GetFieldGroups()
		{
			var groups = new List<TaskField[]>()
			{
				new[] { TaskField.DoneDate, TaskField.PercentDone },
				new[] { TaskField.TimeEstimate, TaskField.TimeEstUnits },
				new[] { TaskField.TimeSpent, TaskField.TimeSpentUnits },
			};

			var handled = new HashSet<TaskField>(groups.SelectMany(g => g))
			{
				// Handled separately
				TaskField.LastMod, TaskField.LastModBy,
				TaskField.Comments, TaskField.CommentsType, TaskField.CustomComments,
			};

			groups.AddRange(TaskField.All.Where(f => !handled.Contains(f)).Select(f => new[] { f }));
			return groups.ToArray();
		}

		// --------------------------------------------------------

		public static MergeResult Merge(TasklistRecord original, TasklistRecord ours, TasklistRecord theirs)
		{
			var result = new MergeResult();
			var merge = new TaskMerge(original, ours, theirs, result.Conflicts);

			result.Tasklist = new TasklistRecord()
			{
				HeaderXml = HeaderMerge.Merge(original.HeaderXml, ours.HeaderXml, theirs.HeaderXml, result.Conflicts),
				NextUniqueId = Math.Max(ours.NextUniqueId, theirs.NextUniqueId),
			};

			result.Tasklist.Tasks.AddRange(merge.MergeTasks());
			return result;
		}

		private TaskMerge(TasklistRecord original, TasklistRecord ours, TasklistRecord theirs, List<MergeConflict> conflicts)
		{
			m_Original = original.Tasks.ToDictionary(t => t.TaskId);
			m_Ours = ours.Tasks.ToDictionary(t => t.TaskId);
			m_Theirs = theirs.Tasks.ToDictionary(t => t.TaskId);
			m_Conflicts = conflicts;
		}

		private List<TaskRecord> MergeTasks()
		{
			foreach (var id in m_Ours.Keys.Union(m_Theirs.Keys))
			{
				var original = Find(m_Original, id);
				var ours = Find(m_Ours, id);
				var theirs = Find(m_Theirs, id);

				if ((ours != null) && (theirs != null))
				{
					// If there is no original then most likely our previous save
					// succeeded without us having received the confirmation
					m_Merged.Add(id, MergeTask(original ?? new TaskRecord() { TaskId = id, ParentTaskId = theirs.ParentTaskId }, ours, theirs));
				}
				else
				{
					// New, or deleted by one but changed by the other
					var task = (ours ?? theirs);

					if ((original == null) || IsModified(original, task))
						m_Merged.Add(id, Clone(task));
				}
			}

			// Resolving either may affect the other
			do
			{
				RestoreMissingTasks();
			}
			while (BreakCircularMove());

			return SortSiblings();
		}

		// --------------------------------------------------------

		private TaskRecord MergeTask(TaskRecord original, TaskRecord ours, TaskRecord theirs)
		{
			var merged = Clone(ours);

			foreach (var group in FieldGroups)
			{
				if (SameFields(group, theirs, original) || SameFields(group, theirs, ours))
					continue;

				bool conflict = !SameFields(group, ours, original);

				foreach (var field in group)
				{
					object value;

					if (conflict)
					{
						if (!SameField(field, theirs, ours) && !SameField(field, theirs, original))
							m_Conflicts.Add(new MergeConflict(MergeConflictKind.Overwritten, theirs, field.XmlName, theirs.GetText(field)));
					}
					else if (theirs.Fields.TryGetValue(field, out value))
					{
						merged.Fields[field] = value;
					}
					else
					{
						merged.Fields.Remove(field);
					}
				}
			}

			CommentsMerge.Merge(original, ours, theirs, merged, m_Conflicts);
			MergeLastModified(original, ours, theirs, merged);

			foreach (TaskListKind kind in Enum.GetValues(typeof(TaskListKind)))
			{
				var list = MergeList(original.GetList(kind), ours.GetList(kind), theirs.GetList(kind));

				merged.GetList(kind).Clear();
				merged.GetList(kind).AddRange(list);
			}

			MergeDependencies(original, ours, theirs, merged);
			MergeCustomValues(original, ours, theirs, merged);

			merged.RecurrenceXml = MergeValue(original.RecurrenceXml, ours.RecurrenceXml, theirs.RecurrenceXml, theirs, TaskXmlSchema.Recurrence);
			merged.ExtraXml = MergeValue(original.ExtraXml, ours.ExtraXml, theirs.ExtraXml, theirs, TaskXmlSchema.Task);
			merged.RefTaskId = MergeId(original.RefTaskId, ours.RefTaskId, theirs.RefTaskId, theirs, TaskXmlSchema.RefTaskId);
			merged.ParentTaskId = MergeId(original.ParentTaskId, ours.ParentTaskId, theirs.ParentTaskId, theirs, ParentId);

			return merged;
		}

		private const string ParentId = "PARENTID";

		private string MergeValue(string original, string ours, string theirs, TaskRecord theirTask, string name)
		{
			if ((theirs == original) || (theirs == ours))
				return ours;

			if (ours == original)
				return theirs;

			m_Conflicts.Add(new MergeConflict(MergeConflictKind.Overwritten, theirTask, name, theirs));
			return ours;
		}

		private uint? MergeId(uint? original, uint? ours, uint? theirs, TaskRecord theirTask, string name)
		{
			var merged = MergeValue(IdToString(original), IdToString(ours), IdToString(theirs), theirTask, name);

			return ((merged.Length == 0) ? (uint?)null : uint.Parse(merged, CultureInfo.InvariantCulture));
		}

		private static string IdToString(uint? id)
		{
			return (id.HasValue ? id.Value.ToString(CultureInfo.InvariantCulture) : "");
		}

		private static void MergeLastModified(TaskRecord original, TaskRecord ours, TaskRecord theirs, TaskRecord merged)
		{
			var fields = new[] { TaskField.LastMod, TaskField.LastModBy };

			if (SameFields(fields, theirs, original))
				return;

			// If both have changed then use the later
			if (!SameFields(fields, ours, original))
			{
				object ourDate, theirDate;

				ours.Fields.TryGetValue(TaskField.LastMod, out ourDate);
				theirs.Fields.TryGetValue(TaskField.LastMod, out theirDate);

				if ((theirDate == null) || ((ourDate != null) && ((DateTime)ourDate >= (DateTime)theirDate)))
					return;
			}

			foreach (var field in fields)
			{
				object value;

				if (theirs.Fields.TryGetValue(field, out value))
					merged.Fields[field] = value;
				else
					merged.Fields.Remove(field);
			}
		}

		/// <summary>
		/// Applies the additions and removals of both
		/// </summary>
		internal static List<string> MergeList(List<string> original, List<string> ours, List<string> theirs)
		{
			if (ours.SequenceEqual(original))
				return theirs;

			var merged = ours.Where(i => (theirs.Contains(i) || !original.Contains(i))).ToList();

			merged.AddRange(theirs.Where(i => (!original.Contains(i) && !ours.Contains(i))));
			return merged;
		}

		private void MergeDependencies(TaskRecord original, TaskRecord ours, TaskRecord theirs, TaskRecord merged)
		{
			Func<TaskRecord, List<string>> targets = (t => t.Dependencies.Select(d => d.DependsOn).Distinct().ToList());
			Func<TaskRecord, string, string> leadIn = ((t, target) =>
			{
				var dependency = t.Dependencies.FirstOrDefault(d => (d.DependsOn == target));

				return (((dependency == null) || !dependency.LeadInDays.HasValue) ? "" :
							dependency.LeadInDays.Value.ToString(CultureInfo.InvariantCulture));
			});

			merged.Dependencies.Clear();

			foreach (var target in MergeList(targets(original), targets(ours), targets(theirs)))
			{
				bool isOurs = targets(ours).Contains(target), isTheirs = targets(theirs).Contains(target);
				string days;

				if (isOurs && isTheirs)
					days = MergeValue(leadIn(original, target), leadIn(ours, target), leadIn(theirs, target), theirs, TaskXmlSchema.DependencyLeadIn);
				else
					days = leadIn(isOurs ? ours : theirs, target);

				merged.Dependencies.Add(new TaskDependency()
				{
					DependsOn = target,
					LeadInDays = ((days.Length == 0) ? (int?)null : int.Parse(days, CultureInfo.InvariantCulture))
				});
			}
		}

		private void MergeCustomValues(TaskRecord original, TaskRecord ours, TaskRecord theirs, TaskRecord merged)
		{
			foreach (var id in ours.CustomValues.Keys.Union(theirs.CustomValues.Keys))
			{
				var value = MergeValue(Find(original.CustomValues, id), Find(ours.CustomValues, id), Find(theirs.CustomValues, id),
									   theirs, TaskXmlSchema.CustomAttribute + ":" + id);

				if (value == null)
					merged.CustomValues.Remove(id);
				else
					merged.CustomValues[id] = value;
			}
		}

		// --------------------------------------------------------

		// A task may have been deleted by one whilst the other added a subtask or reference to it
		private void RestoreMissingTasks()
		{
			var pending = new Queue<TaskRecord>(m_Merged.Values);

			while (pending.Count > 0)
			{
				var task = pending.Dequeue();

				foreach (var id in new[] { task.ParentTaskId, task.RefTaskId })
				{
					if (!id.HasValue || m_Merged.ContainsKey(id.Value))
						continue;

					var missing = (Find(m_Ours, id.Value) ?? Find(m_Theirs, id.Value));

					if (missing != null) // else was already missing beforehand
					{
						var restored = Clone(missing);

						m_Merged.Add(id.Value, restored);
						pending.Enqueue(restored);
					}
				}
			}
		}

		// We may have moved A into B whilst they moved B into A.
		// Because neither ours nor theirs is circular, there will always be 
		// a task in the loop whose parent was chosen by us and can be reverted 
		private bool BreakCircularMove()
		{
			var visited = new HashSet<uint>();

			foreach (var start in m_Merged.Values)
			{
				var path = new List<TaskRecord>();
				var task = start;

				while ((task != null) && visited.Add(task.TaskId))
				{
					path.Add(task);
					task = (task.ParentTaskId.HasValue ? Find(m_Merged, task.ParentTaskId.Value) : null);
				}

				int loop = ((task == null) ? -1 : path.IndexOf(task));

				if (loop == -1)
					continue;

				foreach (var member in path.Skip(loop))
				{
					var theirs = Find(m_Theirs, member.TaskId);

					if ((theirs != null) && (theirs.ParentTaskId != member.ParentTaskId))
					{
						// In this case it's our own value that is lost
						m_Conflicts.Add(new MergeConflict(member.TaskId, ParentId, IdToString(member.ParentTaskId)));

						member.ParentTaskId = theirs.ParentTaskId;
						return true;
					}
				}
			}

			return false;
		}

		// --------------------------------------------------------

		private List<TaskRecord> SortSiblings()
		{
			var original = m_Original.Values.ToLookup(t => t.ParentTaskId ?? 0);
			var ours = m_Ours.Values.ToLookup(t => t.ParentTaskId ?? 0);
			var theirs = m_Theirs.Values.ToLookup(t => t.ParentTaskId ?? 0);
			var merged = m_Merged.Values.ToLookup(t => t.ParentTaskId ?? 0);

			var result = new List<TaskRecord>();

			foreach (var siblings in merged)
			{
				var ids = new HashSet<uint>(siblings.Select(t => t.TaskId));

				var originalOrder = GetOrder(original[siblings.Key], ids);
				var ourOrder = GetOrder(ours[siblings.Key], ids);
				var theirOrder = GetOrder(theirs[siblings.Key], ids);

				var originalIds = new HashSet<uint>(originalOrder);
				var ourIds = new HashSet<uint>(ourOrder);

				bool sorted = !ourOrder.Where(id => originalIds.Contains(id))
									   .SequenceEqual(originalOrder.Where(id => ourIds.Contains(id)));

				var order = (sorted ? ourOrder : theirOrder);

				InsertMissing(order, (sorted ? theirOrder : ourOrder));
				InsertMissing(order, siblings.Select(t => t.TaskId).ToList());

				for (int index = 0; index < order.Count; index++)
				{
					var task = m_Merged[order[index]];

					task.SiblingIndex = index;
					result.Add(task);
				}
			}

			return result;
		}

		private static List<uint> GetOrder(IEnumerable<TaskRecord> siblings, HashSet<uint> wanted)
		{
			return siblings.Where(t => wanted.Contains(t.TaskId))
						   .OrderBy(t => t.SiblingIndex)
						   .ThenBy(t => t.TaskId)
						   .Select(t => t.TaskId)
						   .ToList();
		}

		// Places each missing item after the same item that it follows in 'other'
		private static void InsertMissing(List<uint> order, List<uint> other)
		{
			var present = new HashSet<uint>(order);
			int pos = 0;

			foreach (var id in other)
			{
				if (present.Add(id))
					order.Insert(pos++, id);
				else if ((pos < order.Count) && (order[pos] == id)) // most likely
					pos++;
				else
					pos = (order.IndexOf(id) + 1);
			}
		}

		// --------------------------------------------------------

		private static TValue Find<TKey, TValue>(Dictionary<TKey, TValue> items, TKey key) where TValue : class
		{
			TValue value;

			return (items.TryGetValue(key, out value) ? value : null);
		}

		private static bool SameFields(TaskField[] fields, TaskRecord a, TaskRecord b)
		{
			return fields.All(f => SameField(f, a, b));
		}

		private static bool SameField(TaskField field, TaskRecord a, TaskRecord b)
		{
			return (a.GetText(field) == b.GetText(field));
		}

		// Ignores the task's position, which changes when its siblings do
		private static bool IsModified(TaskRecord a, TaskRecord b)
		{
			return ((a.ParentTaskId != b.ParentTaskId) ||
					(a.RefTaskId != b.RefTaskId) ||
					(a.RecurrenceXml != b.RecurrenceXml) ||
					(a.ExtraXml != b.ExtraXml) ||
					!TaskField.All.All(f => ((f == TaskField.LastMod) || (f == TaskField.LastModBy) || SameField(f, a, b))) ||
					!a.People.SequenceEqual(b.People) ||
					!a.Categories.SequenceEqual(b.Categories) ||
					!a.Tags.SequenceEqual(b.Tags) ||
					!a.FileLinks.SequenceEqual(b.FileLinks) ||
					!a.Dependencies.Select(d => Tuple.Create(d.DependsOn, d.LeadInDays))
						.SequenceEqual(b.Dependencies.Select(d => Tuple.Create(d.DependsOn, d.LeadInDays))) ||
					(a.CustomValues.Count != b.CustomValues.Count) ||
					a.CustomValues.Any(c => (Find(b.CustomValues, c.Key) != c.Value)));
		}

		private static TaskRecord Clone(TaskRecord task)
		{
			var clone = new TaskRecord()
			{
				TaskId = task.TaskId,
				ParentTaskId = task.ParentTaskId,
				SiblingIndex = task.SiblingIndex,
				RefTaskId = task.RefTaskId,
				RecurrenceXml = task.RecurrenceXml,
				ExtraXml = task.ExtraXml,
			};

			foreach (var field in task.Fields)
				clone.Fields.Add(field.Key, field.Value);

			foreach (TaskListKind kind in Enum.GetValues(typeof(TaskListKind)))
				clone.GetList(kind).AddRange(task.GetList(kind));

			foreach (var dependency in task.Dependencies)
				clone.Dependencies.Add(new TaskDependency() { DependsOn = dependency.DependsOn, LeadInDays = dependency.LeadInDays });

			foreach (var custom in task.CustomValues)
				clone.CustomValues.Add(custom.Key, custom.Value);

			return clone;
		}
	}
}
