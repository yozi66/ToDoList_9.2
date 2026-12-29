using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Merges everything in a tasklist except for its tasks
	/// </summary>
	internal static class HeaderMerge
	{
		private const string CustomAttributeDef = "CUSTOMATTRIBDEF";
		private const string Metadata = "METADATA";

		// The values offered in the application's droplists
		private static readonly HashSet<string> Lists = new HashSet<string>(StringComparer.Ordinal)
		{
			"CATEGORY", "TAG", "STATUS", "PERSON", "ALLOCATEDBY", "VERSION",
		};

		// Not worth reporting
		private static readonly HashSet<string> Automatic = new HashSet<string>(StringComparer.Ordinal)
		{
			"APPVER", "FILENAME", "FILEFORMAT", "EARLIESTDUEDATE", "ATTRIBVIS", "LASTSORTBY", "LASTSORTDIR",
		};

		// --------------------------------------------------------

		public static string Merge(string originalXml, string ourXml, string theirXml, List<MergeConflict> conflicts)
		{
			if ((ourXml == theirXml) || (theirXml == originalXml))
				return ourXml;

			var original = TaskXmlSchema.Parse(originalXml).Root;
			var ourDoc = TaskXmlSchema.Parse(ourXml);
			var ours = ourDoc.Root;
			var theirs = TaskXmlSchema.Parse(theirXml).Root;

			// These must be evaluated before the attributes are merged
			string fileVersion = Highest(ours, theirs, "FILEVERSION");
			string nextId = Highest(ours, theirs, TaskXmlSchema.NextUniqueId);

			var latest = ((ParseNumber(theirs, "LASTMOD") > ParseNumber(ours, "LASTMOD")) ? theirs : ours);
			string lastMod = (string)latest.Attribute("LASTMOD");
			string lastModText = (string)latest.Attribute("LASTMODSTRING");

			var merged = new XElement(ours);

			MergeAttributes(original, ours, theirs, merged, "", conflicts);

			merged.SetAttributeValue("FILEVERSION", fileVersion);
			merged.SetAttributeValue(TaskXmlSchema.NextUniqueId, nextId);
			merged.SetAttributeValue("LASTMOD", lastMod);
			merged.SetAttributeValue("LASTMODSTRING", lastModText);

			var names = ours.Elements().Concat(theirs.Elements()).Select(e => e.Name).Distinct().ToList();

			foreach (var name in names)
			{
				var before = original.Elements(name).ToList();
				var our = ours.Elements(name).ToList();
				var their = theirs.Elements(name).ToList();

				List<XElement> result;

				if (name == CustomAttributeDef)
				{
					result = MergeDefinitions(before, our, their, conflicts);
				}
				else if (Lists.Contains(name.ToString()))
				{
					result = TaskMerge.MergeList(Values(before), Values(our), Values(their))
									  .Select(v => new XElement(name, v)).ToList();
				}
				else if ((name == Metadata) && (our.Count == 1) && (their.Count == 1))
				{
					var data = new XElement(our[0]);

					MergeAttributes(before.FirstOrDefault() ?? new XElement(name), our[0], their[0], data, Metadata + ":", conflicts);
					result = new List<XElement>() { data };
				}
				else
				{
					result = our;

					string beforeXml = ToXml(before), ourElementXml = ToXml(our), theirElementXml = ToXml(their);

					if ((ourElementXml == beforeXml) || (our.Count == 0))
						result = ((theirElementXml == beforeXml) ? our : their);
					else if ((theirElementXml != beforeXml) && (theirElementXml != ourElementXml) && (their.Count > 0))
						AddConflict(name.ToString(), theirElementXml, conflicts);
				}

				merged.Elements(name).Remove();
				merged.Add(result.Select(e => new XElement(e)));
			}

			ours.ReplaceWith(merged);
			return TaskXmlSchema.ToXml(ourDoc);
		}

		/// <summary>
		/// Ignores whatever changes with every save
		/// </summary>
		public static bool HasSameContent(string a, string b)
		{
			return ((a == b) || (WithoutCounters(a) == WithoutCounters(b)));
		}

		private static string WithoutCounters(string xml)
		{
			var doc = TaskXmlSchema.Parse(xml);

			foreach (var name in new[] { "FILEVERSION", "LASTMOD", "LASTMODSTRING", TaskXmlSchema.NextUniqueId })
				doc.Root.SetAttributeValue(name, null);

			return TaskXmlSchema.ToXml(doc);
		}

		// --------------------------------------------------------

		private static void MergeAttributes(XElement original, XElement ours, XElement theirs, XElement merged, 
											string prefix, List<MergeConflict> conflicts)
		{
			var names = ours.Attributes().Concat(theirs.Attributes()).Select(a => a.Name).Distinct();

			foreach (var name in names)
			{
				string before = (string)original.Attribute(name);
				string our = (string)ours.Attribute(name);
				string their = (string)theirs.Attribute(name);

				if ((their == before) || (their == our))
					continue;

				if (our == before)
					merged.SetAttributeValue(name, their);
				else if ((prefix.Length > 0) || (name == "PROJECTNAME"))
					AddConflict(prefix + name, their, conflicts);
			}
		}

		private static List<XElement> MergeDefinitions(List<XElement> original, List<XElement> ours, List<XElement> theirs, List<MergeConflict> conflicts)
		{
			var before = ById(original);
			var our = ById(ours);
			var their = ById(theirs);
			var result = new List<XElement>();

			foreach (var id in our.Keys.Concat(their.Keys.Where(k => !our.ContainsKey(k))))
			{
				string beforeXml = ToXml(before, id), ourXml = ToXml(our, id), theirXml = ToXml(their, id);

				// As for tasks, a change takes precedence over a deletion
				if (ourXml == null)
				{
					if (theirXml != beforeXml)
						result.Add(their[id]);
				}
				else if (theirXml == null)
				{
					if (ourXml != beforeXml)
						result.Add(our[id]);
				}
				else if (ourXml == beforeXml)
				{
					result.Add(their[id]);
				}
				else
				{
					result.Add(our[id]);

					if ((theirXml != beforeXml) && (theirXml != ourXml))
						AddConflict(CustomAttributeDef + ":" + id, theirXml, conflicts);
				}
			}

			return result;
		}

		private static Dictionary<string, XElement> ById(List<XElement> elements)
		{
			var result = new Dictionary<string, XElement>(StringComparer.Ordinal);

			foreach (var element in elements)
				result[(string)element.Attribute(TaskXmlSchema.CustomAttributeId) ?? ""] = element;

			return result;
		}

		private static string ToXml(Dictionary<string, XElement> elements, string id)
		{
			XElement element;

			return (elements.TryGetValue(id, out element) ? TaskXmlSchema.ToXml(element) : null);
		}

		private static string ToXml(List<XElement> elements)
		{
			return string.Concat(elements.Select(e => TaskXmlSchema.ToXml(e)));
		}

		private static List<string> Values(List<XElement> elements)
		{
			return elements.Select(e => e.Value).ToList();
		}

		private static void AddConflict(string field, string lostValue, List<MergeConflict> conflicts)
		{
			if (!Automatic.Contains(field))
				conflicts.Add(new MergeConflict(MergeConflictKind.Overwritten, null, field, lostValue));
		}

		private static string Highest(XElement ours, XElement theirs, string name)
		{
			return (string)((ParseNumber(theirs, name) > ParseNumber(ours, name)) ? theirs : ours).Attribute(name);
		}

		private static decimal ParseNumber(XElement element, string name)
		{
			decimal number;

			decimal.TryParse((string)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
			return number;
		}
	}
}
