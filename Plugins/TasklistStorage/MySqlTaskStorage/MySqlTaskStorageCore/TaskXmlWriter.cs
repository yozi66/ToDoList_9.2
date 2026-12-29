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

			foreach (var task in tasklist.GetOrderedTasks())
			{
				var element = BuildTask(task);
				uint parentId = (task.ParentTaskId ?? 0);

				((parentId == 0) ? doc.Root : elements[parentId]).Add(element);
				elements.Add(task.TaskId, element);
			}

			SetNextUniqueId(doc.Root, tasklist);

			return doc;
		}

		// Never allow an existing ID to be handed out again
		private static void SetNextUniqueId(XElement root, TasklistRecord tasklist)
		{
			root.Elements(TaskXmlSchema.NextUniqueId).Remove();
			root.SetAttributeValue(TaskXmlSchema.NextUniqueId, tasklist.GetNextUniqueId().ToString(CultureInfo.InvariantCulture));
		}

		private static XElement BuildTask(TaskRecord task)
		{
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
