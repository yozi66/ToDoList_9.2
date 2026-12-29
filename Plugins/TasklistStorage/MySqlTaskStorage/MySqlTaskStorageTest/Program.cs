using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Without arguments: runs the built-in tests.
	/// With arguments: checks that each given tasklist survives being split
	/// into records and rebuilt. The files themselves are never modified.
	/// With /mysql "connection string": runs the database tests, in a new 
	/// database which is deleted afterwards. Nothing else on the server is touched.
	/// </summary>
	static partial class Program
	{
		static int s_NumFailed = 0;

		static int Main(string[] args)
		{
			if ((args.Length == 2) && (args[0] == "/mysql"))
			{
				RunDatabaseTests(args[1]);
			}
			else if (args.Length > 0)
			{
				foreach (var path in args)
					Run(path, () => CheckFile(path));
			}
			else
			{
				Run("Everything the application writes", TestFullTask);
				Run("Values are typed", TestTypedValues);
				Run("Hierarchy and order", TestHierarchy);
				Run("Records in any order", TestShuffledRecords);
				Run("Reference tasks", TestReference);
				Run("Unknown content", TestUnknownContent);
				Run("Unparseable values", TestUnparseableValues);
				Run("Attributes written as elements", TestAttributesAsElements);
				Run("Text and line breaks", TestText);
				Run("Header", TestHeader);
				Run("Next unique ID", TestNextUniqueId);
				Run("Date precision", TestDatePrecision);
				Run("Costs", TestCosts);
				Run("Local culture is ignored", TestCulture);
				Run("Invalid tasklists", TestInvalidTasklists);
				Run("Invalid records", TestInvalidRecords);
				Run("UTF-16 file", TestFile);
				Run("10000 tasks", TestLargeTasklist);

				RunMergeTests();
			}

			Console.WriteLine((s_NumFailed == 0) ? "All passed" : (s_NumFailed + " FAILED"));
			return ((s_NumFailed == 0) ? 0 : 1);
		}

		// --------------------------------------------------------

		const string FullTask =
			"<TASK ID='7' REFID='0' TITLE='Teszt' STATUS='Nyitott' ALLOCATEDBY='Anna' CREATEDBY='Béla' LASTMODBY='Cili' " +
			"VERSION='1.2' EXTERNALID='X-1' ICONINDEX='12' PRIORITY='-2' RISK='5' PERCENTDONE='40' FLAG='1' LOCK='1' " +
			"COLOR='4294967040' WEBCOLOR='#00FFFF' COST='@12.5' TIMEESTIMATE='1.50000000' TIMEESTUNITS='D' " +
			"TIMESPENT='-0.25000000' TIMESPENTUNITS='H' STARTDATE='45000.00000000' STARTDATESTRING='2023-03-15' " +
			"DUEDATE='45001.62345678' DUEDATESTRING='x' DONEDATE='45002.50000000' CREATIONDATE='44999.12345678' " +
			"LASTMOD='45003.99999999' LASTMODSTRING='x' COMMENTSTYPE='849CF988-79FE-418A-A40D-01FE3AFCAB2C' " +
			"POS='0' POSSTRING='1' CALCCOST='3.00000000' TEXTCOLOR='0' TEXTWEBCOLOR='#000000' PRIORITYCOLOR='15' " +
			"PRIORITYWEBCOLOR='#0F0000' HIGHESTPRIORITY='9' SUBTASKDONE='0/1' GOODASDONE='1' PARTLYDONE='1'>" +
			"<COMMENTS>Megjegyzés</COMMENTS><CUSTOMCOMMENTS>AAEC/w==</CUSTOMCOMMENTS>" +
			"<PERSON>Anna</PERSON><PERSON>Béla</PERSON><CATEGORY>c1</CATEGORY><TAG>t2</TAG><TAG>t1</TAG>" +
			"<FILEREFPATH>C:\\a &amp; b.txt</FILEREFPATH>" +
			"<DEPENDS DEPENDSLEADIN='-3'>4</DEPENDS><DEPENDS>other.tdl?5</DEPENDS>" +
			"<CUSTOMATTRIB ID='CUST_B' VALUE='1|2' VALUEDISPLAY='x'/><CUSTOMATTRIB ID='CUST_A' VALUE='érték' CALC='8' CALCDISPLAY='8'/>" +
			"<CUSTOMATTRIB ID='CUST_C' CALC='8' CALCDISPLAY='8'/>" +
			"<RECURRENCE RECURFREQ='1' RECURSPECIFIC1='2' RECURSPECIFIC2='0' RECURREUSE='1' RECURFROM='0' RECURNUM='-1' RECURREMAINING='-1' RECURPRESERVECOMMENTS='1'>Daily</RECURRENCE>" +
			"<METADATA PLUGINKEY='adat'/></TASK>";

		static void TestFullTask()
		{
			CheckRoundTrip(Tasklist(FullTask));
		}

		static void TestTypedValues()
		{
			var task = TaskXmlReader.ReadString(Tasklist(FullTask)).Tasks.Single();

			AreEqual(7u, task.TaskId);
			AreEqual(null, task.RefTaskId);
			AreEqual(-2L, task.Fields[TaskField.Priority]);
			AreEqual(4294967040L, task.Fields[TaskField.Color]);
			AreEqual(-0.25, task.Fields[TaskField.TimeSpent]);
			AreEqual(new CostValue(12.5, true), task.Fields[TaskField.Cost]);
			AreEqual(new DateTime(2023, 3, 15), task.Fields[TaskField.StartDate]);
			AreEqual(new DateTime(2023, 3, 17, 12, 0, 0), task.Fields[TaskField.DoneDate]);
			AreEqual("0,1,2,255", string.Join(",", (byte[])task.Fields[TaskField.CustomComments]));
			AreEqual("Anna,Béla", string.Join(",", task.People));
			AreEqual("t2,t1", string.Join(",", task.Tags));
			AreEqual(@"C:\a & b.txt", task.FileLinks.Single());
			AreEqual(-3, task.Dependencies[0].LeadInDays);
			AreEqual("other.tdl?5", task.Dependencies[1].DependsOn);
			AreEqual(2, task.CustomValues.Count);
			AreEqual("érték", task.CustomValues["CUST_A"]);
			AreEqual(TaskField.All.Count, task.Fields.Count);

			// Only the metadata is unknown
			AreEqual("<TASK><METADATA PLUGINKEY=\"adat\" /></TASK>", task.ExtraXml);
		}

		const string Tree = "<TASK ID='5' TITLE='a'><TASK ID='9' TITLE='a1'/><TASK ID='2' TITLE='a2'><TASK ID='1' TITLE='a21'/></TASK></TASK><TASK ID='3' TITLE='b'/>";

		static void TestHierarchy()
		{
			var tasks = TaskXmlReader.ReadString(Tasklist(Tree)).Tasks;

			AreEqual("5/-/0 9/5/0 2/5/1 1/2/0 3/-/1", string.Join(" ", tasks.Select(t =>
				string.Format("{0}/{1}/{2}", t.TaskId, (t.ParentTaskId.HasValue ? t.ParentTaskId.ToString() : "-"), t.SiblingIndex))));

			CheckRoundTrip(Tasklist(Tree));
		}

		static void TestShuffledRecords()
		{
			var tasklist = TaskXmlReader.ReadString(Tasklist(Tree));
			tasklist.Tasks.Reverse();

			AreSameTasklist(Tasklist(Tree), TaskXmlWriter.WriteString(tasklist));
		}

		static void TestReference()
		{
			string xml = Tasklist("<TASK ID='1' TITLE='a'/><TASK ID='2' REFID='1' TITLE='a' TEXTCOLOR='0'/>");
			var task = TaskXmlReader.ReadString(xml).Tasks[1];

			AreEqual(1u, task.RefTaskId);
			AreEqual(0, task.Fields.Count);
			AreEqual(null, task.ExtraXml);
			CheckRoundTrip(xml);
		}

		static void TestUnknownContent()
		{
			CheckRoundTrip(Tasklist("<TASK ID='1' TITLE='a' FUTURE='x &lt; y'><NEW A='1'><SUB>s</SUB></NEW><NEW A='2'/>" +
									"<CUSTOMATTRIB ID='C' VALUE='1' FUTURE='2'/><DEPENDS KIND='x'>4</DEPENDS><TASK ID='2' TITLE='b'/></TASK>"));
		}

		static void TestUnparseableValues()
		{
			string xml = Tasklist("<TASK ID='1' REFID='?' PRIORITY='high' DUEDATE='tomorrow' STARTDATE='-1.00000000' COST='$5' " +
								  "TIMESPENT='' COLOR='99999999999' TIMEESTIMATE='1234567890123456.12345678'>" +
								  "<CUSTOMCOMMENTS>***</CUSTOMCOMMENTS></TASK>");

			AreEqual(0, TaskXmlReader.ReadString(xml).Tasks[0].Fields.Count);
			CheckRoundTrip(xml);

			// A proper value takes precedence over what was preserved
			var tasklist = TaskXmlReader.ReadString(xml);
			tasklist.Tasks[0].Fields[TaskField.Priority] = 5L;

			var task = XDocument.Parse(TaskXmlWriter.WriteString(tasklist)).Root.Element("TASK");
			AreEqual("5", (string)task.Attribute("PRIORITY"));
		}

		static void TestAttributesAsElements()
		{
			string title = new string('x', 9000);
			string xml = Tasklist("<TASK ID='1' PERSON='Anna' DEPENDS='2'><TITLE>" + title + "</TITLE>" + 
								  "<CUSTOMATTRIB ID='C'><VALUE>" + title + "</VALUE></CUSTOMATTRIB></TASK>");
			var task = TaskXmlReader.ReadString(xml).Tasks[0];

			AreEqual(title, task.Fields[TaskField.Title]);
			AreEqual(title, task.CustomValues["C"]);
			AreEqual("Anna", task.People.Single());
			AreEqual("2", task.Dependencies.Single().DependsOn);
			AreEqual(null, task.ExtraXml);
			CheckRoundTrip(xml);
		}

		static void TestText()
		{
			string xml = Tasklist("<TASK ID='1' TITLE='Árvíztűrő &lt;&amp;&quot;&apos;&gt; 🙂&#xA;2. sor&#x9;tab' STATUS='' FUTURE='a&#xD;&#xA;b'>" +
								  "<COMMENTS>  a&#xD;\nb\nc&#xD;d  </COMMENTS></TASK>");
			var task = TaskXmlReader.ReadString(xml).Tasks[0];

			AreEqual("Árvíztűrő <&\"'> 🙂\n2. sor\ttab", task.Fields[TaskField.Title]);
			AreEqual("  a\r\nb\nc\rd  ", task.Fields[TaskField.Comments]);
			AreEqual("", task.Fields[TaskField.Status]);
			CheckRoundTrip(xml);
		}

		static void TestHeader()
		{
			string xml = "<?xml-stylesheet type='text/xsl' href='a.xsl'?>" + Tasklist(FullTask,
				"<CUSTOMATTRIBDEF ID='CUST_A' LABEL='l'/><CUSTOMATTRIBDEF ID='CUST_B' LABEL='m'/><TAG>t1</TAG><METADATA K='a&#xD;&#xA;b'/>");
			var tasklist = TaskXmlReader.ReadString(xml);

			IsTrue(!tasklist.HeaderXml.Contains("<TASK"));
			IsTrue(TaskXmlWriter.WriteString(tasklist).Contains("<?xml-stylesheet type='text/xsl' href='a.xsl'?>"));
			CheckRoundTrip(xml);
		}

		static void TestNextUniqueId()
		{
			var tasklist = TaskXmlReader.ReadString(Tasklist(Tree));
			AreEqual(100u, tasklist.NextUniqueId);

			tasklist.NextUniqueId = 4;
			AreEqual("10", (string)XDocument.Parse(TaskXmlWriter.WriteString(tasklist)).Root.Attribute("NEXTUNIQUEID"));
		}

		static void TestDatePrecision()
		{
			var random = new Random(1);

			for (int i = 0; i < 200000; i++)
			{
				string text = string.Format("{0}.{1:00000000}", random.Next(1, 100000), random.Next(100000000));
				object value;

				IsTrue(TaskField.DueDate.TryParse(text, out value));
				AreEqual(text, TaskField.DueDate.Format(value));
			}
		}

		static void TestCosts()
		{
			foreach (var cost in new[] { "12.5|12.5|False", "12,5|12.5|False", "@7|7|True", "-3.25|-3.25|False", "@0|0|True" })
			{
				var parts = cost.Split('|');
				object value;

				IsTrue(TaskField.Cost.TryParse(parts[0], out value));
				AreEqual(double.Parse(parts[1], CultureInfo.InvariantCulture), ((CostValue)value).Amount);
				AreEqual(parts[2], ((CostValue)value).IsRate.ToString());
			}

			object unused;
			IsTrue(!TaskField.Cost.TryParse("1.234,5", out unused));
		}

		static void TestCulture()
		{
			var previous = Thread.CurrentThread.CurrentCulture;

			try
			{
				Thread.CurrentThread.CurrentCulture = new CultureInfo("hu-HU");
				CheckRoundTrip(Tasklist(FullTask));
			}
			finally
			{
				Thread.CurrentThread.CurrentCulture = previous;
			}
		}

		static void TestInvalidTasklists()
		{
			Fails(TasklistFormatError.NotATasklist, () => TaskXmlReader.ReadString("<TODOLIST>"));
			Fails(TasklistFormatError.NotATasklist, () => TaskXmlReader.ReadString("<OTHER/>"));
			Fails(TasklistFormatError.Encrypted, () => TaskXmlReader.ReadString("<TODOLIST DATALEN='4'><ENCODEDDATA><![CDATA[abcd]]></ENCODEDDATA></TODOLIST>"));
			Fails(TasklistFormatError.InvalidTaskId, () => TaskXmlReader.ReadString(Tasklist("<TASK TITLE='a'/>")));
			Fails(TasklistFormatError.InvalidTaskId, () => TaskXmlReader.ReadString(Tasklist("<TASK ID='0'/>")));
			Fails(TasklistFormatError.DuplicateTaskId, () => TaskXmlReader.ReadString(Tasklist("<TASK ID='1'><TASK ID='1'/></TASK>")));
		}

		static void TestInvalidRecords()
		{
			// Missing parent
			var tasklist = TaskXmlReader.ReadString(Tasklist(Tree));
			tasklist.Tasks.RemoveAll(t => t.TaskId == 2);
			Fails(TasklistFormatError.BrokenHierarchy, () => TaskXmlWriter.WriteString(tasklist));

			// Circular parent
			tasklist = TaskXmlReader.ReadString(Tasklist(Tree));
			tasklist.Tasks.Single(t => t.TaskId == 5).ParentTaskId = 1;
			Fails(TasklistFormatError.BrokenHierarchy, () => TaskXmlWriter.WriteString(tasklist));

			// Duplicate
			tasklist = TaskXmlReader.ReadString(Tasklist(Tree));
			tasklist.Tasks.Add(new TaskRecord() { TaskId = 5 });
			Fails(TasklistFormatError.DuplicateTaskId, () => TaskXmlWriter.WriteString(tasklist));
		}

		static void TestFile()
		{
			string path = Path.GetTempFileName();
			string xml = Tasklist(FullTask + "<TASK ID='8' TITLE='🙂'><COMMENTS>a&#xD;\nb&#xD;c\nd</COMMENTS></TASK>");

			try
			{
				File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-16\"?>" + xml, Encoding.Unicode);
				CheckFile(path);

				TaskXmlWriter.WriteFile(TaskXmlReader.ReadFile(path), path);

				var bytes = File.ReadAllBytes(path);
				IsTrue((bytes[0] == 0xFF) && (bytes[1] == 0xFE));
				IsTrue(File.ReadAllText(path).StartsWith("<?xml version=\"1.0\" encoding=\"utf-16\"", StringComparison.Ordinal));
				AreSameTasklist(xml, File.ReadAllText(path));
			}
			finally
			{
				File.Delete(path);
			}
		}

		static void TestLargeTasklist()
		{
			var xml = new StringBuilder();

			for (int i = 0; i < 1000; i++)
			{
				xml.Append(FullTask.Replace("ID='7'", string.Format("ID='{0}'", (i * 10) + 1)).Replace("</TASK>", ""));

				for (int j = 2; j <= 10; j++)
					xml.Append(FullTask.Replace("ID='7'", string.Format("ID='{0}'", (i * 10) + j)));

				xml.Append("</TASK>");
			}

			string source = Tasklist(xml.ToString()).Replace("NEXTUNIQUEID='100'", "NEXTUNIQUEID='10001'");
			var timer = Stopwatch.StartNew();
			var tasklist = TaskXmlReader.ReadString(source);
			string result = TaskXmlWriter.WriteString(tasklist);

			Console.WriteLine("    read + write: {0} ms", timer.ElapsedMilliseconds);
			AreEqual(10000, tasklist.Tasks.Count);
			AreSameTasklist(source, result);
		}

		// --------------------------------------------------------

		static string Tasklist(string tasks, string header = "")
		{
			return "<TODOLIST PROJECTNAME='Próba' FILEFORMAT='12' FILEVERSION='3' NEXTUNIQUEID='100' LASTMOD='45000.50000000'>" + header + tasks + "</TODOLIST>";
		}

		static void CheckRoundTrip(string xml)
		{
			string once = TaskXmlWriter.WriteString(TaskXmlReader.ReadString(xml));
			AreSameTasklist(xml, once);

			// Must be stable or unmodified tasks would appear to have changed
			AreEqual(once, TaskXmlWriter.WriteString(TaskXmlReader.ReadString(once)));
		}

		static void CheckFile(string path)
		{
			var tasklist = TaskXmlReader.ReadFile(path);
			AreSameTasklist(File.ReadAllText(path), TaskXmlWriter.WriteString(tasklist));

			int numExtra = tasklist.Tasks.Count(t => t.ExtraXml != null);
			Console.WriteLine("    {0} tasks, {1} with unrecognised content", tasklist.Tasks.Count, numExtra);
		}

		// Deliberately independent of the code under test: reduces each document 
		// to the sorted 'path = value' lines that the application would load
		static void AreSameTasklist(string expected, string actual)
		{
			var expectedLines = Flatten(expected);
			var actualLines = Flatten(actual);

			var missing = expectedLines.Except(actualLines).ToList();
			var added = actualLines.Except(expectedLines).ToList();

			if ((missing.Count > 0) || (added.Count > 0) || (expectedLines.Count != actualLines.Count))
			{
				throw new Exception(string.Format("Tasklists differ\n      missing: {0}\n      added: {1}",
												  string.Join("\n               ", missing.Take(5)),
												  string.Join("\n             ", added.Take(5))));
			}
		}

		static readonly HashSet<string> CalculatedNames = new HashSet<string>((
			"POS POSSTRING PARENTID PATH ISPARENT TEXTCOLOR BACKCOLOR TEXTWEBCOLOR WEBCOLOR PRIORITYCOLOR PRIORITYWEBCOLOR " +
			"CALCTIMEESTIMATE CALCTIMEESTUNITS CALCTIMESPENT CALCTIMESPENTUNITS CALCTIMEREMAINING CALCTIMEREMAININGUNITS " +
			"CALCSTARTDATE CALCSTARTDATESTRING CALCDUEDATE CALCDUEDATESTRING CALCPERCENTDONE CALCCOST CALCFLAG CALCLOCK " +
			"HIGHESTPRIORITY HIGHESTRISK SUBTASKDONE GOODASDONE PARTLYDONE HTMLCOMMENTS DONEDATESTRING DUEDATESTRING " +
			"STARTDATESTRING CREATIONDATESTRING LASTMODSTRING").Split(' '));

		static List<string> Flatten(string xml)
		{
			var lines = new List<string>();
			var settings = new XmlReaderSettings() { CheckCharacters = false };

			using (var reader = XmlReader.Create(new StringReader(xml), settings))
				Flatten(XDocument.Load(reader).Root, "", false, lines);

			lines.Sort(StringComparer.Ordinal);
			return lines;
		}

		static void Flatten(XElement element, string path, bool inTask, List<string> lines)
		{
			bool isTask = (inTask || (element.Name == "TASK"));
			string text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value));

			if ((text.Length > 0) || (!element.HasAttributes && !element.HasElements))
				AddLine(lines, path, element.Name.ToString(), text);

			bool isReference = ((element.Name == "TASK") && (((string)element.Attribute("REFID") ?? "0") != "0"));

			foreach (var attrib in element.Attributes())
			{
				string name = attrib.Name.ToString();

				if (isTask && IsIgnored(element, name, attrib.Value, isReference))
					continue;

				AddLine(lines, path + "/@", name, attrib.Value);
			}

			var counts = new Dictionary<string, int>();

			foreach (var child in element.Elements())
			{
				string name = child.Name.ToString();

				if (isTask && IsIgnored(element, name, child.Value, isReference))
					continue;

				// Calculated custom attributes
				if (isTask && (name == "CUSTOMATTRIB") && (child.Attribute("VALUE") == null) && (child.Element("VALUE") == null))
					continue;

				// Order matters amongst elements of the same name, 
				// except for custom attributes which are identified by ID
				string key = ((name == "CUSTOMATTRIB") ? ("#" + child.Attribute("ID").Value) : "");
				int count;

				counts.TryGetValue(name + key, out count);
				counts[name + key] = (count + 1);

				bool simple = (!child.HasAttributes && !child.HasElements && (count == 0) && (child.Name != "TASK"));

				if (simple) // Equivalent to an attribute
					AddLine(lines, path + "/@", name, child.Value);
				else
					Flatten(child, string.Format("{0}/{1}{2}[{3}]", path, name, key, count), isTask, lines);
			}
		}

		static bool IsIgnored(XElement parent, string name, string value, bool isReference)
		{
			if (parent.Name == "TASK")
			{
				return (CalculatedNames.Contains(name) || 
						((name == "REFID") && (value == "0")) ||
						((name == "TITLE") && isReference));
			}

			return ((parent.Name == "CUSTOMATTRIB") && ((name == "CALC") || (name == "VALUEDISPLAY") || (name == "CALCDISPLAY")));
		}

		static readonly HashSet<string> NumericNames = new HashSet<string>(
			"COST TIMEESTIMATE TIMESPENT".Split(' '));

		static void AddLine(List<string> lines, string path, string name, string value)
		{
			// '12,5' and '12.50000000' are the same number
			decimal number;
			string prefix = (value.StartsWith("@", StringComparison.Ordinal) ? "@" : "");

			if (NumericNames.Contains(name) &&
				decimal.TryParse(value.Substring(prefix.Length).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
			{
				value = (prefix + number.ToString("0.########", CultureInfo.InvariantCulture));
			}

			lines.Add(string.Format("{0} {1} = {2}", path, name, value));
		}

		// --------------------------------------------------------

		static void Run(string name, Action test)
		{
			try
			{
				test();
				Console.WriteLine("ok      " + name);
			}
			catch (Exception e)
			{
				s_NumFailed++;
				Console.WriteLine("FAILED  {0}\n    {1}", name, e.Message);
			}
		}

		static void Fails(TasklistFormatError error, Action action)
		{
			try
			{
				action();
			}
			catch (TasklistFormatException e)
			{
				AreEqual(error, e.Error);
				return;
			}

			throw new Exception("Expected an error: " + error);
		}

		static void AreEqual(object expected, object actual)
		{
			if (!Equals(expected, actual))
				throw new Exception(string.Format("Expected '{0}' but got '{1}'", expected, actual));
		}

		static void IsTrue(bool condition)
		{
			if (!condition)
				throw new Exception("Condition is false");
		}
	}
}
