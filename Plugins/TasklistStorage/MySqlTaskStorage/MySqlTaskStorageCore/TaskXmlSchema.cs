using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Names and helpers shared by TaskXmlReader and TaskXmlWriter.
	/// Names are from Core\Interfaces\TasklistSchemaDef.h
	/// </summary>
	internal static class TaskXmlSchema
	{
		public const string Root = "TODOLIST";
		public const string NextUniqueId = "NEXTUNIQUEID";
		public const string EncodedData = "ENCODEDDATA";
		public const string EncodedDataLen = "DATALEN";

		public const string Task = "TASK";
		public const string TaskId = "ID";
		public const string RefTaskId = "REFID";

		public const string Dependency = "DEPENDS";
		public const string DependencyLeadIn = "DEPENDSLEADIN";

		public const string CustomAttribute = "CUSTOMATTRIB";
		public const string CustomAttributeId = "ID";
		public const string CustomAttributeValue = "VALUE";

		public const string Recurrence = "RECURRENCE";

		// --------------------------------------------------------

		public static readonly Dictionary<string, TaskField> Fields = 
			TaskField.All.ToDictionary(f => f.XmlName, StringComparer.Ordinal);

		public static readonly Dictionary<string, TaskListKind> Lists = 
			new Dictionary<string, TaskListKind>(StringComparer.Ordinal)
		{
			{ "PERSON",			TaskListKind.Person },
			{ "CATEGORY",		TaskListKind.Category },
			{ "TAG",			TaskListKind.Tag },
			{ "FILEREFPATH",	TaskListKind.FileLink },
		};

		// Values which the application recalculates and ignores when loading.
		// Anything NOT listed here must be preserved, so only add to this 
		// after checking CTaskFile::MergeTaskAttributes
		public static readonly HashSet<string> Calculated = new HashSet<string>(StringComparer.Ordinal)
		{
			"POS", "POSSTRING", "PARENTID", "PATH", "ISPARENT",
			"TEXTCOLOR", "BACKCOLOR", "TEXTWEBCOLOR", "WEBCOLOR", 
			"PRIORITYCOLOR", "PRIORITYWEBCOLOR",
			"CALCTIMEESTIMATE", "CALCTIMEESTUNITS", 
			"CALCTIMESPENT", "CALCTIMESPENTUNITS",
			"CALCTIMEREMAINING", "CALCTIMEREMAININGUNITS",
			"CALCSTARTDATE", "CALCSTARTDATESTRING", 
			"CALCDUEDATE", "CALCDUEDATESTRING",
			"CALCPERCENTDONE", "CALCCOST", "CALCFLAG", "CALCLOCK",
			"HIGHESTPRIORITY", "HIGHESTRISK",
			"SUBTASKDONE", "GOODASDONE", "PARTLYDONE", "HTMLCOMMENTS",
			"DONEDATESTRING", "DUEDATESTRING", "STARTDATESTRING", 
			"CREATIONDATESTRING", "LASTMODSTRING",
		};

		public static readonly HashSet<string> CalculatedCustomAttribute = new HashSet<string>(StringComparer.Ordinal)
		{
			"CALC", "VALUEDISPLAY", "CALCDISPLAY",
		};

		// --------------------------------------------------------

		// Entitize so that line breaks survive exactly as they were
		public static string ToXml(XNode node)
		{
			var settings = new XmlWriterSettings()
			{
				OmitXmlDeclaration = true,
				NewLineHandling = NewLineHandling.Entitize,
				CheckCharacters = false,
			};

			var output = new StringBuilder();

			using (var writer = XmlWriter.Create(output, settings))
				node.WriteTo(writer);

			return output.ToString();
		}

		public static XDocument Parse(string xml)
		{
			using (var reader = XmlReader.Create(new StringReader(xml), ReaderSettings))
				return XDocument.Load(reader);
		}

		public static XmlReaderSettings ReaderSettings
		{
			get
			{
				return new XmlReaderSettings()
				{
					CheckCharacters = false,
					DtdProcessing = DtdProcessing.Prohibit,
					XmlResolver = null,
				};
			}
		}
	}
}
