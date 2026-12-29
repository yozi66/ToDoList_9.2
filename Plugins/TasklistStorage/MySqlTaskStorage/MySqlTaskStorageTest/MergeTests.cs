using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	static partial class Program
	{
		static void RunMergeTests()
		{
			Run("Merge: only one side changed", TestMergeOneSided);
			Run("Merge: different attributes", TestMergeDifferentAttributes);
			Run("Merge: same attribute", TestMergeSameAttribute);
			Run("Merge: related attributes", TestMergeRelatedAttributes);
			Run("Merge: lists", TestMergeLists);
			Run("Merge: new tasks", TestMergeNewTasks);
			Run("Merge: deleted tasks", TestMergeDeletedTasks);
			Run("Merge: moved tasks", TestMergeMovedTasks);
			Run("Merge: order", TestMergeOrder);
			Run("Merge: unconfirmed save", TestMergeUnconfirmedSave);
			Run("Merge: header", TestMergeHeader);
			Run("Merge: text", TestMergeText);
			Run("Merge: simple text comments", TestMergeSimpleComments);
			Run("Merge: markdown comments", TestMergeMarkdown);
			Run("Merge: HTML comments", TestMergeHtml);
			Run("Merge: rich text comments", TestMergeRichText);
			Run("Merge: other comments", TestMergeOtherComments);
			Run("Merge: random text", TestMergeRandomText);
			Run("Merge: random tasks", TestMergeRandomTasks);
			Run("Merge: 10000 tasks", TestMergeLarge);
		}

		// --------------------------------------------------------

		static TasklistRecord Tasks(string tasks)
		{
			return TaskXmlReader.ReadString(MergeTasklist(tasks));
		}

		// All the task IDs in these tests are lower than this
		static string MergeTasklist(string tasks)
		{
			return Tasklist(tasks).Replace("NEXTUNIQUEID='100'", "NEXTUNIQUEID='20000'");
		}

		static MergeResult Merge(string original, string ours, string theirs)
		{
			var result = TaskMerge.Merge(Tasks(original), Tasks(ours), Tasks(theirs));

			TaskXmlWriter.WriteString(result.Tasklist); // throws if the hierarchy is broken
			return result;
		}

		static void Merges(string original, string ours, string theirs, string expected, string conflicts = "")
		{
			var result = Merge(original, ours, theirs);

			AreSameTasklist(MergeTasklist(expected), TaskXmlWriter.WriteString(result.Tasklist));
			AreEqual(conflicts, string.Join(" ", result.Conflicts.Select(c => (c.TaskId + "/" + c.Field + "=" + c.LostValue))));
		}

		// --------------------------------------------------------

		static void TestMergeOneSided()
		{
			const string Changed = "<TASK ID='5' TITLE='A'><TASK ID='1' TITLE='a21' PRIORITY='3'/><TASK ID='200' TITLE='új'/></TASK><TASK ID='3' TITLE='b'/>";

			Merges(Tree, Tree, Tree, Tree);
			Merges(Tree, Changed, Tree, Changed);
			Merges(Tree, Tree, Changed, Changed);
			Merges(Tree, Changed, Changed, Changed);
			Merges(FullTask, FullTask, "<TASK ID='7'/>", "<TASK ID='7'/>");
			Merges("<TASK ID='7'/>", "<TASK ID='7'/>", FullTask, FullTask);
			Merges("<TASK ID='7'/>", FullTask, "<TASK ID='7'/>", FullTask);
		}

		static void TestMergeDifferentAttributes()
		{
			Merges("<TASK ID='1' TITLE='a' STATUS='x' RISK='1'><CUSTOMATTRIB ID='C' VALUE='1'/></TASK>",
				   "<TASK ID='1' TITLE='b' STATUS='x' RISK='1' DUEDATE='45000.00000000'><CUSTOMATTRIB ID='C' VALUE='1'/><CUSTOMATTRIB ID='D' VALUE='4'/></TASK>",
				   "<TASK ID='1' TITLE='a' STATUS='y'><CUSTOMATTRIB ID='C' VALUE='2'/><RECURRENCE RECURFREQ='1'>Daily</RECURRENCE></TASK>",
				   "<TASK ID='1' TITLE='b' STATUS='y' DUEDATE='45000.00000000'><CUSTOMATTRIB ID='C' VALUE='2'/><CUSTOMATTRIB ID='D' VALUE='4'/><RECURRENCE RECURFREQ='1'>Daily</RECURRENCE></TASK>");
		}

		static void TestMergeSameAttribute()
		{
			Merges("<TASK ID='1' TITLE='a' LASTMOD='1.00000000' LASTMODBY='X'><CUSTOMATTRIB ID='C' VALUE='1'/></TASK>",
				   "<TASK ID='1' TITLE='b' LASTMOD='2.00000000' LASTMODBY='Anna'><CUSTOMATTRIB ID='C' VALUE='2'/></TASK>",
				   "<TASK ID='1' TITLE='c' LASTMOD='3.00000000' LASTMODBY='Béla'/>",
				   "<TASK ID='1' TITLE='b' LASTMOD='3.00000000' LASTMODBY='Béla'><CUSTOMATTRIB ID='C' VALUE='2'/></TASK>",
				   "1/TITLE=c 1/CUSTOMATTRIB:C=");

			AreEqual("Béla", Merge("<TASK ID='1' TITLE='a'/>", "<TASK ID='1' TITLE='b'/>", "<TASK ID='1' TITLE='c' LASTMODBY='Béla'/>").Conflicts[0].LostModBy);
		}

		static void TestMergeRelatedAttributes()
		{
			// Must not end up with a completion date and 50%
			Merges("<TASK ID='1' PERCENTDONE='10'/>",
				   "<TASK ID='1' PERCENTDONE='50'/>",
				   "<TASK ID='1' PERCENTDONE='100' DONEDATE='45000.00000000'/>",
				   "<TASK ID='1' PERCENTDONE='50'/>",
				   "1/DONEDATE=45000.00000000 1/PERCENTDONE=100");

			Merges("<TASK ID='1' TIMESPENT='1.00000000' TIMESPENTUNITS='H'/>",
				   "<TASK ID='1' TIMESPENT='2.00000000' TIMESPENTUNITS='H'/>",
				   "<TASK ID='1' TIMESPENT='1.00000000' TIMESPENTUNITS='D'/>",
				   "<TASK ID='1' TIMESPENT='2.00000000' TIMESPENTUNITS='H'/>",
				   "1/TIMESPENTUNITS=D");
		}

		static void TestMergeLists()
		{
			Merges("<TASK ID='1'><TAG>a</TAG><TAG>b</TAG><TAG>c</TAG><DEPENDS>4</DEPENDS><DEPENDS DEPENDSLEADIN='1'>5</DEPENDS></TASK>",
				   "<TASK ID='1'><TAG>b</TAG><TAG>c</TAG><TAG>x</TAG><DEPENDS>4</DEPENDS><DEPENDS DEPENDSLEADIN='1'>5</DEPENDS><DEPENDS>6</DEPENDS></TASK>",
				   "<TASK ID='1'><TAG>a</TAG><TAG>b</TAG><TAG>y</TAG><TAG>x</TAG><DEPENDS DEPENDSLEADIN='2'>5</DEPENDS></TASK>",
				   "<TASK ID='1'><TAG>b</TAG><TAG>x</TAG><TAG>y</TAG><DEPENDS DEPENDSLEADIN='2'>5</DEPENDS><DEPENDS>6</DEPENDS></TASK>");
		}

		static void TestMergeNewTasks()
		{
			Merges("<TASK ID='1'/><TASK ID='2'/>",
				   "<TASK ID='1'><TASK ID='100'/></TASK><TASK ID='101'/><TASK ID='2'/>",
				   "<TASK ID='1'><TASK ID='200'/></TASK><TASK ID='2'/><TASK ID='201'/>",
				   "<TASK ID='1'><TASK ID='100'/><TASK ID='200'/></TASK><TASK ID='101'/><TASK ID='2'/><TASK ID='201'/>");
		}

		static void TestMergeDeletedTasks()
		{
			const string Original = "<TASK ID='1' TITLE='a'><TASK ID='2' TITLE='b'/><TASK ID='3' TITLE='c'/></TASK><TASK ID='4' TITLE='d'/>";
			const string Deleted = "<TASK ID='4' TITLE='d'/>";

			Merges(Original, Deleted, Original, Deleted);
			Merges(Original, Original, Deleted, Deleted);

			// Modified, which also restores the parent but not the sibling
			const string Modified = "<TASK ID='1' TITLE='a'><TASK ID='2' TITLE='B'/><TASK ID='3' TITLE='c'/></TASK><TASK ID='4' TITLE='d'/>";
			const string Restored = "<TASK ID='1' TITLE='a'><TASK ID='2' TITLE='B'/></TASK><TASK ID='4' TITLE='d'/>";

			Merges(Original, Deleted, Modified, Restored);
			Merges(Original, Modified, Deleted, Restored);

			// New subtask
			Merges(Original, Deleted,
				   "<TASK ID='1' TITLE='a'><TASK ID='2' TITLE='b'><TASK ID='200'/></TASK><TASK ID='3' TITLE='c'/></TASK><TASK ID='4' TITLE='d'/>",
				   "<TASK ID='1' TITLE='a'><TASK ID='2' TITLE='b'><TASK ID='200'/></TASK></TASK><TASK ID='4' TITLE='d'/>");

			// New reference
			Merges(Original, Original + "<TASK ID='100' REFID='4'/>",
				   Original.Replace(Deleted, ""),
				   Original + "<TASK ID='100' REFID='4'/>");

			// Moved out of the way before the parent was deleted
			Merges(Original, Deleted,
				   "<TASK ID='1' TITLE='a'><TASK ID='3' TITLE='c'/></TASK><TASK ID='4' TITLE='d'><TASK ID='2' TITLE='b'/></TASK>",
				   "<TASK ID='4' TITLE='d'><TASK ID='2' TITLE='b'/></TASK>");

			// A change in position alone does not count as a modification
			Merges("<TASK ID='1'/><TASK ID='2'/>", "<TASK ID='1'/>", "<TASK ID='2'/><TASK ID='1'/>", "<TASK ID='1'/>");
		}

		static void TestMergeMovedTasks()
		{
			const string Original = "<TASK ID='1'/><TASK ID='2'/><TASK ID='3'/>";

			// Moved by one, modified by the other
			Merges(Original, "<TASK ID='1'><TASK ID='3'/></TASK><TASK ID='2'/>", "<TASK ID='1'/><TASK ID='2'/><TASK ID='3' RISK='1'/>",
				   "<TASK ID='1'><TASK ID='3' RISK='1'/></TASK><TASK ID='2'/>");

			// Moved by both
			Merges(Original, "<TASK ID='1'><TASK ID='3'/></TASK><TASK ID='2'/>", "<TASK ID='1'/><TASK ID='2'><TASK ID='3'/></TASK>",
				   "<TASK ID='1'><TASK ID='3'/></TASK><TASK ID='2'/>", "3/PARENTID=2");

			// Each into the other
			Merges(Original, "<TASK ID='1'><TASK ID='2'/></TASK><TASK ID='3'/>", "<TASK ID='2'><TASK ID='1'/></TASK><TASK ID='3'/>",
				   "<TASK ID='2'><TASK ID='1'/></TASK><TASK ID='3'/>", "2/PARENTID=1");
		}

		static void TestMergeOrder()
		{
			Func<string, string> tasks = (ids => string.Concat(ids.Split(' ').Select(i => "<TASK ID='" + i + "'/>")));
			Action<string, string, string, string> check = ((original, ours, theirs, expected) => 
				Merges(tasks(original), tasks(ours), tasks(theirs), tasks(expected)));

			check("1 2 3", "1 2 3", "3 1 2", "3 1 2");
			check("1 2 3", "3 1 2", "1 2 3", "3 1 2");
			check("1 2 3", "3 1 2", "1 2 20 3", "3 1 2 20");
			check("1 2 3", "1 10 2 3", "3 2 1", "3 2 1 10");
			check("1 2 3", "10 1 2 3", "20 1 2 3", "10 20 1 2 3");
			check("1 2 3", "2 1 3", "3 2 1", "2 1 3");
		}

		static void TestMergeUnconfirmedSave()
		{
			// Our previous save reached the database but we did not get the 
			// confirmation, so 'theirs' is what we ourselves had saved
			Merges("<TASK ID='1' TITLE='a'/>",
				   "<TASK ID='1' TITLE='b'/><TASK ID='100' TITLE='új' RISK='2'/>",
				   "<TASK ID='1' TITLE='b'/><TASK ID='100' TITLE='új'/>",
				   "<TASK ID='1' TITLE='b'/><TASK ID='100' TITLE='új' RISK='2'/>");
		}

		static void TestMergeHeader()
		{
			Func<string, string, TasklistRecord> read = ((attribs, elements) => 
				TaskXmlReader.ReadString("<TODOLIST " + attribs + ">" + elements + "</TODOLIST>"));

			var result = TaskMerge.Merge(
				read("PROJECTNAME='p' FILEVERSION='3' NEXTUNIQUEID='10' LASTMOD='5.00000000' LASTMODSTRING='x'",
					 "<CUSTOMATTRIBDEF ID='A' LABEL='a'/><CUSTOMATTRIBDEF ID='B' LABEL='b'/><CUSTOMATTRIBDEF ID='C' LABEL='c'/><TAG>t</TAG><METADATA K='1'/><ATTRIBVIS><COL>1</COL></ATTRIBVIS>"),
				read("PROJECTNAME='q' FILEVERSION='5' NEXTUNIQUEID='12' LASTMOD='6.00000000' LASTMODSTRING='y'",
					 "<CUSTOMATTRIBDEF ID='A' LABEL='a1'/><CUSTOMATTRIBDEF ID='B' LABEL='b'/><CUSTOMATTRIBDEF ID='D' LABEL='d'/><TAG>t</TAG><TAG>u</TAG><METADATA K='1' L='2'/><ATTRIBVIS><COL>1</COL></ATTRIBVIS>"),
				read("PROJECTNAME='r' FILEVERSION='4' NEXTUNIQUEID='2010' LASTMOD='7.00000000' LASTMODSTRING='z'",
					 "<CUSTOMATTRIBDEF ID='A' LABEL='a2'/><CUSTOMATTRIBDEF ID='B' LABEL='b2'/><CUSTOMATTRIBDEF ID='C' LABEL='c'/><CUSTOMATTRIBDEF ID='E' LABEL='e'/><TAG>v</TAG><METADATA K='3'/><ATTRIBVIS><COL>2</COL></ATTRIBVIS>"));

			AreEqual("<TODOLIST PROJECTNAME=\"q\" FILEVERSION=\"5\" NEXTUNIQUEID=\"2010\" LASTMOD=\"7.00000000\" LASTMODSTRING=\"z\">" +
					 "<CUSTOMATTRIBDEF ID=\"A\" LABEL=\"a1\" /><CUSTOMATTRIBDEF ID=\"B\" LABEL=\"b2\" /><CUSTOMATTRIBDEF ID=\"D\" LABEL=\"d\" /><CUSTOMATTRIBDEF ID=\"E\" LABEL=\"e\" />" +
					 "<TAG>u</TAG><TAG>v</TAG><METADATA K=\"3\" L=\"2\" /><ATTRIBVIS><COL>2</COL></ATTRIBVIS></TODOLIST>", result.Tasklist.HeaderXml);
			AreEqual("PROJECTNAME CUSTOMATTRIBDEF:A", string.Join(" ", result.Conflicts.Select(c => c.Field)));
			AreEqual(2010u, result.Tasklist.NextUniqueId);
		}

		// --------------------------------------------------------

		static void TestMergeText()
		{
			Action<string, string, string, string, bool> check = ((original, ours, theirs, expected, expectOverlap) =>
			{
				bool overlapped;
				string merged = TextMerge.MergeLines(original.Replace('|', '\n'), ours.Replace('|', '\n'), theirs.Replace('|', '\n'), out overlapped);

				AreEqual(expected, merged.Replace('\n', '|'));
				AreEqual(expectOverlap, overlapped);
			});

			check("a|b|c", "A|b|c", "a|b|C", "A|b|C", false);
			check("a|b|c", "A|b|c", "a|B|c", "A|B|c", false);				// Adjacent
			check("a|b|c", "x|a|b|c", "a|b|c|y", "x|a|b|c|y", false);
			check("a|b|c", "x|a|b|c", "A|b|c", "x|A|b|c", false);			// Inserted before changed
			check("a|b|c", "A|b|c", "x|a|b|c", "x|A|b|c", false);
			check("a", "a|x", "a|y", "a|x|y", false);						// Both append
			check("a", "a|x|y", "a|x", "a|x|y", false);						// Same line
			check("", "x", "y", "x|y", false);
			check("a|b|c", "a|c", "a|b|c|d", "a|c|d", false);
			check("a|b|c", "a|c", "a|B|c", "a|B|c", false);					// Deleted and changed
			check("a|b|c", "a|x|c", "a|y|c", "a|x|y|c", true);				// Same line changed
			check("Egy. Kettő. Három.", "Egy! Kettő. Három.", "Egy. Kettő. Négy.", "Egy! Kettő. Négy.", false);
			check("Egy. Kettő.", "Egy. Kettő x.", "Egy. Kettő y.", "Egy. Kettő x.|Egy. Kettő y.", true);

			bool unused;
			AreEqual("A\r\nb\r\nC", TextMerge.MergeLines("a\r\nb\r\nc", "A\r\nb\r\nc", "a\nb\nC", out unused));
		}

		static string Comments(string type, string text, string native = null)
		{
			return string.Format("<TASK ID='1' COMMENTSTYPE='{0}' LASTMODBY='Béla'><COMMENTS>{1}</COMMENTS>{2}</TASK>", type, text,
								 ((native == null) ? "" : ("<CUSTOMCOMMENTS>" + Convert.ToBase64String(Encoding.Unicode.GetBytes(native)) + "</CUSTOMCOMMENTS>")));
		}

		static string NativeText(MergeResult result)
		{
			return Encoding.Unicode.GetString(Native(result));
		}

		static byte[] Native(MergeResult result)
		{
			return (byte[])result.Tasklist.Tasks[0].Fields[TaskField.CustomComments];
		}

		static object PlainText(MergeResult result)
		{
			return result.Tasklist.Tasks[0].Fields[TaskField.Comments];
		}

		const string PLAIN = "PLAIN_TEXT", MARKDOWN = "BAA4E079-268B-4B9B-B7C8-6D15CCF058A2", 
					 HTML = "FE0B6B6E-2B61-4AEB-AA0D-98DBE5942F02", RTF = "849CF988-79FE-418A-A40D-01FE3AFCAB2C", 
					 SPREADSHEET = "BBDCAEDF-B297-4E09-BBFB-B308358628B9";

		static void TestMergeSimpleComments()
		{
			var result = Merge(Comments(PLAIN, "a\nb"), Comments(PLAIN, "a\nb\nx"), Comments(PLAIN, "A\nb"));
			AreEqual("A\nb\nx", PlainText(result));
			AreEqual(0, result.Conflicts.Count);

			result = Merge(Comments(PLAIN, "a"), Comments(PLAIN, "x"), Comments(PLAIN, "y"));
			AreEqual("x\ny", PlainText(result));
			AreEqual(MergeConflictKind.KeptBoth, result.Conflicts.Single().Kind);
			AreEqual(null, result.Conflicts.Single().LostValue);

			// Changed is kept over deleted
			AreEqual("y", PlainText(Merge(Comments(PLAIN, "a"), Comments(PLAIN, ""), Comments(PLAIN, "y"))));
			AreEqual("x", PlainText(Merge(Comments(PLAIN, "a"), Comments(PLAIN, "x"), Comments(PLAIN, ""))));
		}

		static void TestMergeMarkdown()
		{
			var result = Merge(Comments(MARKDOWN, "T\nb", "# T\n**b**"), Comments(MARKDOWN, "T\nb\nx", "# T\n**b**\n*x*"), Comments(MARKDOWN, "U\nb", "# U\n**b**"));

			AreEqual("# U\n**b**\n*x*", NativeText(result));
			AreEqual("U\nb\nx", PlainText(result));
			AreEqual(0, result.Conflicts.Count);
		}

		static void TestMergeHtml()
		{
			var result = Merge(Comments(HTML, "a\nb", "<P>a</P><P>b</P>"), 
							   Comments(HTML, "a\nb\nx", "<P>a</P><P>b</P><P><B>x</B></P>"),
							   Comments(HTML, "A\nb", "<P><I>A</I></P><P>b</P>"));

			AreEqual("<P><I>A</I></P><P>b</P><P><B>x</B></P>", NativeText(result));
			AreEqual("A\nb\nx", PlainText(result));
			AreEqual(0, result.Conflicts.Count);

			// Same paragraph
			result = Merge(Comments(HTML, "a", "<P>a</P>"), Comments(HTML, "x", "<P>x</P>"), Comments(HTML, "1 &lt; 2", "<P>1 &lt; 2</P>"));

			AreEqual("<P>x</P><p>--- B&#233;la</p><p>1 &lt; 2</p>", NativeText(result));
			AreEqual("x\n--- Béla\n1 < 2", PlainText(result));
			AreEqual(MergeConflictKind.Appended, result.Conflicts.Single().Kind);
			AreEqual(HTML, result.Conflicts.Single().LostFormat);

			// Would otherwise leave a stray </DIV>
			result = Merge(Comments(HTML, "a\nb", "<DIV><P>a</P><P>b</P></DIV>"), 
						   Comments(HTML, "a\nb", "<P>a</P><P>b</P>"),
						   Comments(HTML, "a\nb\nc", "<DIV><P>a</P><P>b</P><B>c</B></DIV>"));

			AreEqual("<P>a</P><P>b</P><p>--- B&#233;la</p><p>c</p>", NativeText(result));
		}

		// Mimics Compression::Compress
		static byte[] Compress(string rtf)
		{
			var bytes = Encoding.ASCII.GetBytes(rtf + "\0");
			uint a = 1, b = 0;

			foreach (var value in bytes)
			{
				a = (a + value) % 65521;
				b = (b + a) % 65521;
			}

			using (var output = new MemoryStream())
			{
				output.Write(BitConverter.GetBytes(bytes.Length), 0, 4);
				output.WriteByte(0x78);
				output.WriteByte(0x9C);

				using (var deflate = new DeflateStream(output, CompressionMode.Compress, true))
					deflate.Write(bytes, 0, bytes.Length);

				output.Write(new[] { (byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a }, 0, 4);
				return output.ToArray();
			}
		}

		static string RtfComments(string text, byte[] native)
		{
			return Comments(RTF, text).Replace("</TASK>", "<CUSTOMCOMMENTS>" + Convert.ToBase64String(native) + "</CUSTOMCOMMENTS></TASK>");
		}

		static void TestMergeRichText()
		{
			const string Start = @"{\rtf1\ansi{\fonttbl{\f0 Tahoma;}}\b ";
			string original = RtfComments("a", Compress(Start + "a}\r\n"));
			string ours = RtfComments("x", Compress(Start + "x}\r\n"));
			string theirs = RtfComments("a\n{ő}\\", Compress(Start + @"a\par ...}" + "\r\n"));

			var result = Merge(original, ours, theirs);
			string heading = @"\par\pard\plain\f0\fs20 --- B\u233?la";

			AreEqual(Start + "x" + heading + @"\par\pard\plain\f0\fs20 \{\u337?\}\\" + "}\r\n", Encoding.ASCII.GetString(Native(result)));
			AreEqual("x\n--- Béla\n{ő}\\", PlainText(result));
			AreEqual(MergeConflictKind.Appended, result.Conflicts.Single().Kind);
			IsTrue(theirs.Contains(result.Conflicts.Single().LostValue));

			// Without having reloaded, we save again. Must not accumulate
			string oursAgain = RtfComments("xx", Compress(Start + "xx}\r\n"));
			string merged = RtfComments((string)PlainText(result), Native(result));

			result = Merge(ours, oursAgain, merged);
			AreEqual("xx\n--- Béla\n{ő}\\", PlainText(result));

			// Not RTF at all
			result = Merge(original, ours, RtfComments("a\nb", new byte[] { 1, 2, 3 }));
			AreEqual("x\n--- Béla\nb", PlainText(result));

			result = Merge(original, RtfComments("x", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }), theirs);
			AreEqual("x", PlainText(result));
			AreEqual(MergeConflictKind.Overwritten, result.Conflicts.Single().Kind);
		}

		static void TestMergeOtherComments()
		{
			// Cannot be merged
			var result = Merge(Comments(SPREADSHEET, "a", "1"), Comments(SPREADSHEET, "x", "2"), Comments(SPREADSHEET, "y", "3"));

			AreEqual("2", NativeText(result));
			AreEqual("x", PlainText(result));
			AreEqual(MergeConflictKind.Overwritten, result.Conflicts.Single().Kind);
			AreEqual(Convert.ToBase64String(Encoding.Unicode.GetBytes("3")), result.Conflicts.Single().LostValue);

			// Different formats
			result = Merge(Comments(PLAIN, "a"), Comments(MARKDOWN, "a\nx", "a\n*x*"), Comments(PLAIN, "a\ny"));

			AreEqual("a\n*x*\n\n--- Béla\n\ny", NativeText(result));
			AreEqual("a\ny", result.Conflicts.Single().LostValue);
		}

		// --------------------------------------------------------

		static void TestMergeRandomText()
		{
			var random = new Random(2);

			for (int i = 0; i < 20000; i++)
			{
				var original = Enumerable.Range(0, random.Next(8)).Select(n => (random.Next(4) == 0) ? "" : ("o" + n)).ToList();
				var ours = EditLines(random, original, "a" + i + "_");
				var theirs = EditLines(random, original, "b" + i + "_");
				bool unused;

				string o = string.Join("\n", original), a = string.Join("\n", ours), b = string.Join("\n", theirs);
				string merged = TextMerge.MergeLines(o, a, b, out unused);
				var lines = merged.Split('\n');

				// Everything written by either must be present exactly once
				foreach (var line in ours.Concat(theirs).Where(l => !original.Contains(l)))
					AreEqual(1, lines.Count(l => (l == line)));

				// and so must everything that neither has removed
				foreach (var line in original.Where(l => (l != "") && ours.Contains(l) && theirs.Contains(l)))
					AreEqual(1, lines.Count(l => (l == line)));

				AreEqual(a, TextMerge.MergeLines(o, a, o, out unused));
				AreEqual(b, TextMerge.MergeLines(o, o, b, out unused));
			}
		}

		static List<string> EditLines(Random random, List<string> original, string prefix)
		{
			var lines = original.ToList();

			for (int n = random.Next(4); n > 0; n--)
			{
				int pos = random.Next(lines.Count + 1);
				int action = ((pos == lines.Count) ? 0 : random.Next(3));

				if (action == 0)
					lines.Insert(pos, prefix + n);
				else if (action == 1)
					lines[pos] = (prefix + n);
				else
					lines.RemoveAt(pos);
			}

			return lines;
		}

		static void TestMergeRandomTasks()
		{
			var random = new Random(3);

			for (int i = 0; i < 5000; i++)
			{
				var original = new TasklistRecord() { HeaderXml = "<TODOLIST />" };

				for (uint id = 1; id <= 8; id++)
					AddTask(random, original, id);

				var ours = EditTasks(random, original, 100);
				var theirs = EditTasks(random, original, 200);

				var merged = TaskMerge.Merge(original, ours, theirs).Tasklist;
				string xml = TaskXmlWriter.WriteString(merged); // Throws if the hierarchy is broken

				foreach (var id in original.Tasks.Concat(ours.Tasks).Concat(theirs.Tasks).Select(t => t.TaskId).Distinct())
				{
					var o = Task(original, id);
					var a = Task(ours, id);
					var b = Task(theirs, id);
					var m = Task(merged, id);

					// New or changed tasks must be present
					if (o == null)
						IsTrue(m != null);
					else if (((a != null) && IsChanged(o, a)) || ((b != null) && IsChanged(o, b)))
						IsTrue(m != null);

					if ((m == null) || (o == null) || (a == null) || (b == null))
						continue;

					foreach (var field in new[] { TaskField.Title, TaskField.Status, TaskField.Risk })
					{
						string before = o.GetText(field), our = a.GetText(field), their = b.GetText(field);

						AreEqual(((our != before) ? our : their), m.GetText(field));
					}
				}

				// Until reloading, 'ours' becomes the original and must not undo what was merged
				AreEqual(xml, TaskXmlWriter.WriteString(TaskMerge.Merge(ours, ours, merged).Tasklist));

				AreEqual(TaskXmlWriter.WriteString(ours), TaskXmlWriter.WriteString(TaskMerge.Merge(original, ours, original).Tasklist));
				AreEqual(TaskXmlWriter.WriteString(theirs), TaskXmlWriter.WriteString(TaskMerge.Merge(original, original, theirs).Tasklist));
			}
		}

		static TaskRecord Task(TasklistRecord tasklist, uint id)
		{
			return tasklist.Tasks.FirstOrDefault(t => (t.TaskId == id));
		}

		static bool IsChanged(TaskRecord a, TaskRecord b)
		{
			return ((a.ParentTaskId != b.ParentTaskId) || a.Fields.Keys.Union(b.Fields.Keys).Any(f => (a.GetText(f) != b.GetText(f))));
		}

		static void AddTask(Random random, TasklistRecord tasklist, uint id)
		{
			var parent = ((random.Next(3) == 0) || (tasklist.Tasks.Count == 0)) ? (uint?)null : tasklist.Tasks[random.Next(tasklist.Tasks.Count)].TaskId;
			var task = new TaskRecord() { TaskId = id, ParentTaskId = parent, SiblingIndex = random.Next(100) };

			task.Fields[TaskField.Title] = ("t" + id);
			tasklist.Tasks.Add(task);
			tasklist.NextUniqueId = Math.Max(tasklist.NextUniqueId, id + 1);
		}

		static TasklistRecord EditTasks(Random random, TasklistRecord original, uint nextId)
		{
			var tasklist = TaskXmlReader.ReadString(TaskXmlWriter.WriteString(original));

			for (int n = random.Next(6); n > 0; n--)
			{
				if (tasklist.Tasks.Count == 0)
				{
					AddTask(random, tasklist, nextId++);
					continue;
				}

				var task = tasklist.Tasks[random.Next(tasklist.Tasks.Count)];

				switch (random.Next(5))
				{
				case 0:
					AddTask(random, tasklist, nextId++);
					break;

				case 1: // Delete including subtasks
					var ids = new HashSet<uint>() { task.TaskId };

					while (tasklist.Tasks.Any(t => (t.ParentTaskId.HasValue && ids.Contains(t.ParentTaskId.Value) && ids.Add(t.TaskId))))
					{
					}

					tasklist.Tasks.RemoveAll(t => ids.Contains(t.TaskId));
					break;

				case 2: // Move, but not into itself
					var parent = tasklist.Tasks[random.Next(tasklist.Tasks.Count)];
					var ancestor = parent;

					while ((ancestor != null) && (ancestor != task))
						ancestor = (ancestor.ParentTaskId.HasValue ? Task(tasklist, ancestor.ParentTaskId.Value) : null);

					if (ancestor == null)
						task.ParentTaskId = parent.TaskId;
					break;

				default:
					if (random.Next(2) == 0)
						task.Fields[TaskField.Title] = ("t" + random.Next(1000));
					else if (random.Next(2) == 0)
						task.Fields[TaskField.Status] = ("s" + random.Next(1000));
					else
						task.Fields[TaskField.Risk] = (long)random.Next(10);
					break;
				}
			}

			return TaskXmlReader.ReadString(TaskXmlWriter.WriteString(tasklist));
		}

		static void TestMergeLarge()
		{
			var xml = string.Concat(Enumerable.Range(1, 10000).Select(i => FullTask.Replace("ID='7'", "ID='" + i + "'")));
			var original = Tasks(xml);
			var ours = Tasks(xml);
			var theirs = Tasks(xml);

			ours.Tasks[5].Fields[TaskField.Title] = "x";
			theirs.Tasks[6].Fields[TaskField.Title] = "y";
			theirs.Tasks.Reverse(1000, 5000);

			for (int i = 0; i < theirs.Tasks.Count; i++)
				theirs.Tasks[i].SiblingIndex = i;

			var timer = Stopwatch.StartNew();
			var merged = TaskMerge.Merge(original, ours, theirs);

			Console.WriteLine("    merge: {0} ms", timer.ElapsedMilliseconds);
			AreEqual("x", merged.Tasklist.Tasks.Single(t => (t.TaskId == 6)).Fields[TaskField.Title]);
			AreEqual("y", merged.Tasklist.Tasks.Single(t => (t.TaskId == 7)).Fields[TaskField.Title]);
			AreEqual(0, merged.Conflicts.Count);
		}
	}
}
