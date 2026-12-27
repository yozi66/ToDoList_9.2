using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Rebuilds a tasklist (.tdl) from its records. The records may be in any order.
	/// </summary>
	public static class TaskXmlWriter
	{
		public static void WriteFile(TasklistRecord tasklist, string path)
		{
			var settings = new XmlWriterSettings()
			{
				Encoding = Encoding.Unicode, // UTF-16 with BOM, as written by the application
				NewLineHandling = NewLineHandling.Entitize,
				CheckCharacters = false,
			};

			// Build first so that a failure does not leave a partial file
			var doc = Build(tasklist);

			using (var writer = XmlWriter.Create(path, settings))
				doc.Save(writer);
		}

		public static string WriteString(TasklistRecord tasklist)
		{
			return TaskXmlSchema.ToXml(Build(tasklist));
		}

		// --------------------------------------------------------

		private static XDocument Build(TasklistRecord tasklist)
		{
			var doc = TaskXmlSchema.Parse(tasklist.HeaderXml);
			var elements = new Dictionary<uint, XElement>();

			foreach (var task in tasklist.Tasks)
			{
				if (elements.ContainsKey(task.TaskId))
				{
					throw new TasklistFormatException(TasklistFormatError.DuplicateTaskId,
													  string.Format("More than one task has the ID {0}", task.TaskId));
				}

				elements.Add(task.TaskId, BuildTask(task));
			}

			// Work down from the root so that tasks with a missing 
			// parent or in a loop are detected rather than silently lost
			var subtasks = tasklist.Tasks.ToLookup(t => t.ParentTaskId ?? 0);
			var pending = new Queue<uint>();
			int numAdded = 0;

			pending.Enqueue(0);

			while (pending.Count > 0)
			{
				uint parentId = pending.Dequeue();
				var parent = ((parentId == 0) ? doc.Root : elements[parentId]);

				foreach (var task in subtasks[parentId].OrderBy(t => t.SiblingIndex).ThenBy(t => t.TaskId))
				{
					parent.Add(elements[task.TaskId]);
					pending.Enqueue(task.TaskId);
					numAdded++;
				}
			}

			if (numAdded != tasklist.Tasks.Count)
			{
				throw new TasklistFormatException(TasklistFormatError.BrokenHierarchy,
												  string.Format("{0} task(s) have a missing or circular parent", 
																(tasklist.Tasks.Count - numAdded)));
			}

			SetNextUniqueId(doc.Root, tasklist);

			return doc;
		}

		// Never allow an existing ID to be handed out again
		private static void SetNextUniqueId(XElement root, TasklistRecord tasklist)
		{
			uint nextId = Math.Max(1, tasklist.NextUniqueId);

			foreach (var task in tasklist.Tasks)
				nextId = Math.Max(nextId, task.TaskId + 1);

			root.Elements(TaskXmlSchema.NextUniqueId).Remove();
			root.SetAttributeValue(TaskXmlSchema.NextUniqueId, nextId.ToString(CultureInfo.InvariantCulture));
		}

		private static XElement BuildTask(TaskRecord task)
		{
			if (task.TaskId == 0)
				throw new TasklistFormatException(TasklistFormatError.InvalidTaskId, "A task has no valid ID");

			var element = new XElement(TaskXmlSchema.Task);

			element.SetAttributeValue(TaskXmlSchema.TaskId, task.TaskId.ToString(CultureInfo.InvariantCulture));

			if (task.RefTaskId.HasValue)
				element.SetAttributeValue(TaskXmlSchema.RefTaskId, task.RefTaskId.Value.ToString(CultureInfo.InvariantCulture));

			foreach (var field in TaskField.All)
			{
				object value;

				if (!task.Fields.TryGetValue(field, out value))
					continue;

				if (field.IsElement)
					element.Add(new XElement(field.XmlName, field.Format(value)));
				else
					element.SetAttributeValue(field.XmlName, field.Format(value));
			}

			foreach (var list in TaskXmlSchema.Lists)
			{
				foreach (var item in task.GetList(list.Value))
					element.Add(new XElement(list.Key, item));
			}

			foreach (var dependency in task.Dependencies)
			{
				var child = new XElement(TaskXmlSchema.Dependency, dependency.DependsOn);

				if (dependency.LeadInDays.HasValue)
				{
					child.SetAttributeValue(TaskXmlSchema.DependencyLeadIn,
											dependency.LeadInDays.Value.ToString(CultureInfo.InvariantCulture));
				}

				element.Add(child);
			}

			foreach (var custom in task.CustomValues.OrderBy(c => c.Key, StringComparer.Ordinal))
			{
				element.Add(new XElement(TaskXmlSchema.CustomAttribute,
										 new XAttribute(TaskXmlSchema.CustomAttributeId, custom.Key),
										 new XAttribute(TaskXmlSchema.CustomAttributeValue, custom.Value)));
			}

			if (task.RecurrenceXml != null)
				element.Add(TaskXmlSchema.Parse(task.RecurrenceXml).Root);

			if (task.ExtraXml != null)
			{
				var extra = TaskXmlSchema.Parse(task.ExtraXml).Root;

				foreach (var attrib in extra.Attributes())
				{
					// A field that has since been given a proper value takes precedence
					if (element.Attribute(attrib.Name) == null)
						element.Add(new XAttribute(attrib));
				}

				element.Add(extra.Nodes());
			}

			return element;
		}
	}
}
