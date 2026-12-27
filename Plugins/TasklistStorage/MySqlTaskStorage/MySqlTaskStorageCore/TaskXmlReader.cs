using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Splits a tasklist (.tdl) into one record per task.
	/// 
	/// Everything the application would load is preserved. Values that are not 
	/// recognised, or cannot be parsed, are retained in TaskRecord.ExtraXml. 
	/// </summary>
	public static class TaskXmlReader
	{
		public static TasklistRecord ReadFile(string path)
		{
			using (var reader = XmlReader.Create(path, TaskXmlSchema.ReaderSettings))
				return Read(reader);
		}

		public static TasklistRecord ReadString(string xml)
		{
			using (var reader = XmlReader.Create(new System.IO.StringReader(xml), TaskXmlSchema.ReaderSettings))
				return Read(reader);
		}

		// --------------------------------------------------------

		private static TasklistRecord Read(XmlReader reader)
		{
			XDocument doc;

			try
			{
				doc = XDocument.Load(reader);
			}
			catch (XmlException e)
			{
				throw new TasklistFormatException(TasklistFormatError.NotATasklist, "The tasklist is not valid XML", e);
			}

			var root = doc.Root;

			if (root.Name != TaskXmlSchema.Root)
				throw new TasklistFormatException(TasklistFormatError.NotATasklist, "The file is not a tasklist");

			// Encryption replaces all the tasks with a single block
			if ((GetValue(root, TaskXmlSchema.EncodedDataLen) != null) || 
				(root.Element(TaskXmlSchema.EncodedData) != null))
			{
				throw new TasklistFormatException(TasklistFormatError.Encrypted, "The tasklist is encrypted");
			}

			var tasklist = new TasklistRecord();
			var taskIds = new HashSet<uint>();

			ReadTasks(root, null, tasklist.Tasks, taskIds);

			uint nextId;

			if (TryParseId(GetValue(root, TaskXmlSchema.NextUniqueId), out nextId) && (nextId > 0))
				tasklist.NextUniqueId = nextId;

			root.Elements(TaskXmlSchema.Task).Remove();
			tasklist.HeaderXml = TaskXmlSchema.ToXml(doc);

			return tasklist;
		}

		private static void ReadTasks(XElement parent, uint? parentId, List<TaskRecord> tasks, HashSet<uint> taskIds)
		{
			int index = 0;

			foreach (var element in parent.Elements(TaskXmlSchema.Task))
			{
				var task = ReadTask(element);

				if (!taskIds.Add(task.TaskId))
				{
					throw new TasklistFormatException(TasklistFormatError.DuplicateTaskId,
													  string.Format("More than one task has the ID {0}", task.TaskId));
				}

				task.ParentTaskId = parentId;
				task.SiblingIndex = index++;
				tasks.Add(task);

				ReadTasks(element, task.TaskId, tasks, taskIds); // RECURSIVE CALL
			}
		}

		private static TaskRecord ReadTask(XElement element)
		{
			var task = new TaskRecord();

			if (!TryParseId((string)element.Attribute(TaskXmlSchema.TaskId), out task.TaskId) || (task.TaskId == 0))
			{
				throw new TasklistFormatException(TasklistFormatError.InvalidTaskId,
												  string.Format("The task '{0}' has no valid ID", (string)element.Attribute("TITLE")));
			}

			// All 'true' tasks have a reference ID of zero
			uint refId;
			bool validRef = TryParseId(GetValue(element, TaskXmlSchema.RefTaskId), out refId);

			if (validRef && (refId != 0))
				task.RefTaskId = refId;

			var extra = new XElement(TaskXmlSchema.Task);

			foreach (var attrib in element.Attributes())
			{
				string name = attrib.Name.ToString();

				if ((name == TaskXmlSchema.TaskId) || (validRef && (name == TaskXmlSchema.RefTaskId)))
					continue;

				if (!ReadValue(task, name, attrib.Value))
					extra.Add(new XAttribute(attrib));
			}

			foreach (var node in element.Nodes())
			{
				var child = (node as XElement);

				if (child != null)
				{
					if (child.Name == TaskXmlSchema.Task)
						continue; // Handled by caller

					if (validRef && (child.Name == TaskXmlSchema.RefTaskId))
						continue;

					if (!ReadElement(task, child))
						extra.Add(new XElement(child));
				}
				else
				{
					extra.Add(node); // Added by copy
				}
			}

			if (extra.HasAttributes || extra.Nodes().Any())
				task.ExtraXml = TaskXmlSchema.ToXml(extra);

			return task;
		}

		private static bool ReadElement(TaskRecord task, XElement element)
		{
			string name = element.Name.ToString();

			switch (name)
			{
			case TaskXmlSchema.Dependency:
				return ReadDependency(task, element);

			case TaskXmlSchema.CustomAttribute:
				return ReadCustomValue(task, element);

			case TaskXmlSchema.Recurrence:
				if (task.RecurrenceXml != null)
					return false;

				task.RecurrenceXml = TaskXmlSchema.ToXml(element);
				return true;
			}

			// The application treats attributes and simple elements alike, 
			// and writes long attributes as elements
			if (element.HasAttributes || element.HasElements)
				return TaskXmlSchema.Calculated.Contains(name);

			return ReadValue(task, name, element.Value);
		}

		// Returns false if the value needs to be preserved elsewhere
		private static bool ReadValue(TaskRecord task, string name, string text)
		{
			if (TaskXmlSchema.Calculated.Contains(name))
				return true;

			TaskListKind kind;

			if (TaskXmlSchema.Lists.TryGetValue(name, out kind))
			{
				// The application never writes empty or duplicate items
				var list = task.GetList(kind);

				if ((text.Length > 0) && !list.Contains(text))
					list.Add(text);

				return true;
			}

			if (name == TaskXmlSchema.Dependency) // Single dependency as an attribute
			{
				task.Dependencies.Add(new TaskDependency() { DependsOn = text });
				return true;
			}

			TaskField field;

			if (!TaskXmlSchema.Fields.TryGetValue(name, out field))
				return false;

			// The title of a reference is a copy of the original's
			if ((field == TaskField.Title) && task.RefTaskId.HasValue)
				return true;

			object value;

			if (task.Fields.ContainsKey(field) || !field.TryParse(text, out value))
				return false;

			task.Fields.Add(field, value);
			return true;
		}

		private static bool ReadDependency(TaskRecord task, XElement element)
		{
			if (element.HasElements || element.Attributes().Any(a => a.Name != TaskXmlSchema.DependencyLeadIn))
				return false;

			var dependency = new TaskDependency() { DependsOn = element.Value };
			var leadIn = element.Attribute(TaskXmlSchema.DependencyLeadIn);

			if (leadIn != null)
			{
				int days;

				if (!int.TryParse(leadIn.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out days))
					return false;

				dependency.LeadInDays = days;
			}

			task.Dependencies.Add(dependency);
			return true;
		}

		private static bool ReadCustomValue(TaskRecord task, XElement element)
		{
			// Check that we understand all of it
			var names = element.Attributes().Select(a => a.Name.ToString())
							   .Concat(element.Elements().Select(e => e.Name.ToString())).ToList();

			names.RemoveAll(n => TaskXmlSchema.CalculatedCustomAttribute.Contains(n));

			bool hasValue = names.Remove(TaskXmlSchema.CustomAttributeValue);
			bool hasId = names.Remove(TaskXmlSchema.CustomAttributeId);

			if (!hasId || (names.Count > 0) || element.Elements().Any(e => e.HasAttributes || e.HasElements))
				return false;

			if (!hasValue)
				return true; // Purely calculated

			string id = GetValue(element, TaskXmlSchema.CustomAttributeId);

			if (task.CustomValues.ContainsKey(id))
				return false;

			task.CustomValues.Add(id, GetValue(element, TaskXmlSchema.CustomAttributeValue));
			return true;
		}

		// --------------------------------------------------------

		private static string GetValue(XElement element, string name)
		{
			return ((string)element.Attribute(name) ?? (string)element.Element(name));
		}

		private static bool TryParseId(string text, out uint id)
		{
			return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
		}
	}
}
