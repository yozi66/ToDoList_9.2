using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

using MySql.Data.MySqlClient;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	static partial class Program
	{
		static string s_ConnectionString;

		static void RunDatabaseTests(string connectionString)
		{
			string database = ("tdl_test_" + Guid.NewGuid().ToString("N"));
			var builder = new MySqlConnectionStringBuilder(connectionString) { Database = "", Pooling = false };

			using (var server = new MySqlConnection(builder.ConnectionString))
			{
				server.Open();
				Sql(server, "CREATE DATABASE " + database);

				try
				{
					builder.Database = database;
					s_ConnectionString = builder.ConnectionString;

					Run("Database: create tables", TestSchema);
					Run("Database: round trip", TestDatabaseRoundTrip);
					Run("Database: extreme values", TestDatabaseExtremes);
					Run("Database: local culture is ignored", TestDatabaseCulture);
					Run("Database: only changes are written", TestDatabaseMinimalWrites);
					Run("Database: random changes", TestDatabaseRandomChanges);
					Run("Database: two people", TestDatabaseTwoPeople);
					Run("Database: saving repeatedly without reloading", TestDatabaseWithoutReloading);
					Run("Database: conflicts are logged", TestDatabaseConflicts);
					Run("Database: reserved IDs", TestDatabaseReservedIds);
					Run("Database: ID collision", TestDatabaseIdCollision);
					Run("Database: overwrite", TestDatabaseOverwrite);
					Run("Database: deleted tasklist", TestDatabaseDeletedTasklist);
					Run("Database: failure whilst saving", TestDatabaseFailure);
					Run("Database: connection lost whilst saving", TestDatabaseConnectionLost);
					Run("Database: unconfirmed save", TestDatabaseUnconfirmedSave);
					Run("Database: value too large", TestDatabaseTooLarge);
					Run("Database: other programs", TestDatabaseOtherPrograms);
					Run("Database: damaged tasklist", TestDatabaseDamaged);
					Run("Database: many people at once", TestDatabaseThreads);
					Run("Database: 10000 tasks", TestDatabaseLarge);
				}
				finally
				{
					Sql(server, "DROP DATABASE " + database);
				}
			}
		}

		// --------------------------------------------------------

		static MySqlConnection Connect()
		{
			var conn = new MySqlConnection(s_ConnectionString);
			conn.Open();

			return conn;
		}

		static object Sql(MySqlConnection conn, string sql)
		{
			using (var command = new MySqlCommand(sql, conn) { CommandTimeout = 120 })
				return command.ExecuteScalar();
		}

		static string Sql(string sql)
		{
			using (var conn = Connect())
				return Convert.ToString(Sql(conn, sql), CultureInfo.InvariantCulture);
		}

		// Each call uses its own connection, as the plugin will
		static T Db<T>(Func<TaskRepository, T> action)
		{
			using (var conn = Connect())
				return action(new TaskRepository(conn));
		}

		static uint Create(string tasks)
		{
			return Db(r => r.Create("Lista", Tasks(tasks), "Teszt")).Session.TasklistId;
		}

		static TasklistSession Load(uint id)
		{
			return Db(r => r.Load(id));
		}

		static SaveResult Save(TasklistSession session, TasklistRecord ours, string name = "Teszt")
		{
			return Db(r => r.Save(session, ours, name));
		}

		// As if the application had loaded, modified and saved it
		static TasklistRecord Edit(TasklistSession session, Action<TasklistRecord> edit)
		{
			return Edit(session.Tasklist, edit);
		}

		static TasklistRecord Edit(TasklistRecord original, Action<TasklistRecord> edit)
		{
			var tasklist = TaskXmlReader.ReadString(TaskXmlWriter.WriteString(original));

			edit(tasklist);
			return TaskXmlReader.ReadString(TaskXmlWriter.WriteString(tasklist));
		}

		static string SetFileVersion(string headerXml, int version)
		{
			var header = XElement.Parse(headerXml);

			header.SetAttributeValue("FILEVERSION", version);
			return header.ToString(SaveOptions.DisableFormatting);
		}

		static uint AddNew(TasklistRecord tasklist, string title, uint? parent = null)
		{
			var task = new TaskRecord() { TaskId = tasklist.NextUniqueId++, ParentTaskId = parent, SiblingIndex = 1000000 };

			task.Fields[TaskField.Title] = title;
			tasklist.Tasks.Add(task);

			return task.TaskId;
		}

		static void IsSame(TasklistRecord expected, TasklistRecord actual)
		{
			var diff = TaskDiff.Compare(expected, actual);

			AreEqual("0/0/0/0", string.Format("{0}/{1}/{2}/{3}", diff.Added.Count, diff.Changed.Count, diff.Moved.Count, diff.Deleted.Count));
			AreEqual(expected.HeaderXml, actual.HeaderXml);
		}

		static void Fails(TaskStorageError error, Action action)
		{
			try
			{
				action();
			}
			catch (TaskStorageException e)
			{
				if (e.Error != error)
					throw new Exception(string.Format("Expected {0} but got {1}: {2}", error, e.Error, e));

				return;
			}

			throw new Exception("Expected " + error);
		}

		static string Titles(TasklistRecord tasklist)
		{
			return string.Join(" ", tasklist.GetOrderedTasks().Select(t => t.GetText(TaskField.Title)));
		}

		// --------------------------------------------------------

		static void TestSchema()
		{
			// Several at once
			var errors = new List<Exception>();
			var threads = Enumerable.Range(0, 4).Select(i => new Thread(() =>
			{
				try
				{
					using (var conn = Connect())
						SchemaManager.Prepare(conn);
				}
				catch (Exception e)
				{
					lock (errors)
						errors.Add(e);
				}
			})).ToList();

			threads.ForEach(t => t.Start());
			threads.ForEach(t => t.Join());

			if (errors.Count > 0)
				throw errors[0];

			AreEqual("1", Sql("SELECT COUNT(*) FROM tdl_schema"));
			AreEqual("7", Sql("SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE()"));

			// Must not touch what a later version has created
			Sql("INSERT INTO tdl_schema VALUES (99, NOW())");

			using (var conn = Connect())
				Fails(TaskStorageError.NewerSchema, () => SchemaManager.Prepare(conn));

			Sql("DELETE FROM tdl_schema WHERE Version = 99");
		}

		static void TestDatabaseRoundTrip()
		{
			string xml = MergeTasklist(FullTask + Tree.Replace("TITLE='b'", "TITLE='ő😀 \\ &apos; &quot; %_ @p0 ?&#10;&#9;x'") + 
									   "<TASK ID='20' REFID='7' FUTURE='x'/><TASK ID='21' TITLE='' STATUS=' '><CUSTOMATTRIB ID='x' VALUE=''/><CUSTOMATTRIB ID='X' VALUE='1'/></TASK>" +
									   "<TASK ID='22' PRIORITY='high' COST='0'><CUSTOMCOMMENTS/></TASK>");
			var tasklist = TaskXmlReader.ReadString(xml);

			uint id = Db(r => r.Create("Név 'x' ő😀", tasklist, "Béla")).Session.TasklistId;
			var loaded = Load(id).Tasklist;

			IsSame(tasklist, loaded);
			AreEqual(TaskField.All.Count, loaded.Tasks.Single(t => (t.TaskId == 7)).Fields.Count);

			loaded.NextUniqueId = tasklist.NextUniqueId;
			AreSameTasklist(xml, TaskXmlWriter.WriteString(loaded));

			var summary = Db(r => r.GetTasklists()).Single(t => (t.TasklistId == id));

			AreEqual("Név 'x' ő😀", summary.Name);
			AreEqual("Béla", summary.SavedBy);
			IsTrue(Math.Abs((DateTime.UtcNow - summary.SavedAt).TotalMinutes) < 1);

			// Usable from SQL
			AreEqual("2023-03-15", Sql("SELECT DATE_FORMAT(StartDate, '%Y-%m-%d') FROM tdl_tasks WHERE TaskId = 7 AND TasklistId = " + id));
			AreEqual("Anna", Sql("SELECT Value FROM tdl_task_values WHERE Kind = 'person' AND Pos = 0 AND TaskId = 7 AND TasklistId = " + id));
		}

		static void TestDatabaseExtremes()
		{
			var tasklist = Tasks("<TASK ID='1'/>");
			var random = new Random(4);

			for (uint i = 2; i < 2000; i++)
			{
				var task = new TaskRecord() { TaskId = i, SiblingIndex = (int)i };

				foreach (var field in TaskField.All)
				{
					string text;

					switch (field.Type)
					{
					case FieldType.Integer:	text = new[] { "-2147483648", "4294967295", "0", "-1" }[random.Next(4)]; break;
					case FieldType.Date:	text = (random.NextDouble() * ((random.Next(2) == 0) ? 60000 : 2958465)).ToString("F8", CultureInfo.InvariantCulture); break;
					case FieldType.Cost:
					case FieldType.Number:	text = ((random.NextDouble() - 0.5) * Math.Pow(10, random.Next(8))).ToString("F8", CultureInfo.InvariantCulture); break;
					case FieldType.Binary:	text = Convert.ToBase64String(Enumerable.Range(0, 256).Select(b => (byte)(b ^ i)).ToArray()); break;
					default:				text = new string((char)random.Next(' ', 0xD7FF), random.Next(300)); break;
					}

					object value;

					if (field.TryParse(text, out value))
						task.Fields.Add(field, value);
				}

				tasklist.Tasks.Add(task);
			}

			IsSame(tasklist, Load(Db(r => r.Create("x", tasklist, null)).Session.TasklistId).Tasklist);
		}

		static void TestDatabaseCulture()
		{
			var culture = Thread.CurrentThread.CurrentCulture;

			try
			{
				Thread.CurrentThread.CurrentCulture = new CultureInfo("hu-HU");
				IsSame(Tasks(FullTask), Load(Create(FullTask)).Tasklist);
			}
			finally
			{
				Thread.CurrentThread.CurrentCulture = culture;
			}
		}

		static void TestDatabaseMinimalWrites()
		{
			uint id = Create("<TASK ID='1' TITLE='a'><TAG>x</TAG></TASK><TASK ID='2' TITLE='b'><TAG>x</TAG></TASK><TASK ID='3' TITLE='c'><TAG>x</TAG></TASK><TASK ID='4' TITLE='d'/>");
			var session = Load(id);

			Sql("CREATE TABLE test_log (N INT AUTO_INCREMENT PRIMARY KEY, Text VARCHAR(100))");

			foreach (var table in new[] { "tdl_tasks", "tdl_task_values" })
			{
				foreach (var action in new[] { "INSERT", "UPDATE", "DELETE" })
				{
					Sql(string.Format("CREATE TRIGGER log_{0}_{1} AFTER {1} ON {0} FOR EACH ROW INSERT INTO test_log (Text) VALUES (CONCAT('{2}{3}', {4}.TaskId))",
									  table, action, ((table == "tdl_tasks") ? "" : "tag"), action[0], ((action == "DELETE") ? "OLD" : "NEW")));
				}
			}

			Func<Action<TasklistRecord>, string> save = (edit =>
			{
				Sql("TRUNCATE test_log");
				session = Save(session, Edit(session, edit)).Session;

				return Sql("SELECT IFNULL(GROUP_CONCAT(Text ORDER BY N SEPARATOR ' '), '') FROM test_log");
			});

			try
			{
				AreEqual("", save(t => { }));
				AreEqual("U4", save(t => { t.Tasks[3].Fields[TaskField.Title] = "D"; }));
				AreEqual("tagD2 U2 tagI2", save(t => { t.Tasks[1].Fields[TaskField.Title] = "B"; }));
				AreEqual("U4", save(t => { t.Tasks[3].ParentTaskId = 1; }));
				AreEqual("D3", save(t => { t.Tasks.RemoveAll(x => (x.TaskId == 3)); }));
				AreEqual("I" + session.Tasklist.NextUniqueId, save(t => AddNew(t, "e")));
			}
			finally
			{
				foreach (var table in new[] { "tdl_tasks", "tdl_task_values" })
				{
					foreach (var action in new[] { "INSERT", "UPDATE", "DELETE" })
						Sql(string.Format("DROP TRIGGER log_{0}_{1}", table, action));
				}

				Sql("DROP TABLE test_log");
			}

			IsSame(session.Tasklist, Load(id).Tasklist);
			AreEqual("7", Sql("SELECT Revision FROM tdl_tasklists WHERE TasklistId = " + id));
		}

		static void TestDatabaseRandomChanges()
		{
			var random = new Random(5);
			uint id = Create(string.Concat(Enumerable.Range(1, 8).Select(i => FullTask.Replace("ID='7'", "ID='" + i + "'"))));
			uint nextId = 1000;

			var anna = Load(id);
			var bela = Load(id);

			for (int i = 0; i < 150; i++)
			{
				var ours = EditTasks(random, anna.Tasklist, nextId += 100);
				ours.Tasks.ForEach(t => t.Tags.Reverse());

				// Either of them, with or without reloading
				var expected = TaskMerge.Merge(anna.Tasklist, ours, Load(id).Tasklist).Tasklist;
				var result = Save(anna, ours);

				AreEqual(0, TaskDiff.Compare(expected, Load(id).Tasklist).Changed.Count);
				IsTrue(TaskDiff.Compare(expected, Load(id).Tasklist).IsEmpty);

				if (result.MergedSession != null)
					IsTrue(TaskDiff.Compare(expected, result.MergedSession.Tasklist).IsEmpty);

				anna = bela;
				bela = (((result.MergedSession != null) && (random.Next(2) == 0)) ? result.MergedSession : result.Session);
			}
		}

		// --------------------------------------------------------

		static void TestDatabaseTwoPeople()
		{
			uint id = Create("<TASK ID='1' TITLE='a'/><TASK ID='2' TITLE='b'/><TASK ID='3' TITLE='c'/>");
			var anna = Load(id);
			var bela = Load(id);

			uint annaTask = 0, belaTask = 0;

			var result = Save(anna, Edit(anna, t =>
			{
				t.Tasks[0].Fields[TaskField.Status] = "kész";
				annaTask = AddNew(t, "anna");
			}));

			IsTrue(result.MergedSession == null);

			result = Save(bela, Edit(bela, t =>
			{
				t.Tasks[0].Fields[TaskField.Title] = "A";
				t.Tasks.RemoveAt(2);
				belaTask = AddNew(t, "béla");
			}));

			IsTrue(annaTask != belaTask);
			AreEqual(0, result.Conflicts.Count);

			var stored = Load(id).Tasklist;

			AreEqual("A anna b béla", string.Join(" ", Titles(stored).Split(' ').OrderBy(t => t, StringComparer.Ordinal)));
			AreEqual("kész", stored.Tasks.Single(t => (t.TaskId == 1)).GetText(TaskField.Status));
			IsSame(stored, result.MergedSession.Tasklist);

			// Continuing with the merged tasklist
			var next = Save(result.MergedSession, Edit(result.MergedSession, t => AddNew(t, "x")));

			IsTrue(next.MergedSession == null);
			IsSame(next.Session.Tasklist, Load(id).Tasklist);
		}

		static void TestDatabaseWithoutReloading()
		{
			uint id = Create("<TASK ID='1' TITLE='a'/><TASK ID='2' TITLE='b'/>");
			var anna = Load(id);
			var bela = Load(id);

			anna = Save(anna, Edit(anna, t => { t.Tasks[0].Fields[TaskField.Status] = "kész"; AddNew(t, "anna"); })).Session;

			// Béla never gets to see Anna's changes but must not undo them either
			for (int i = 0; i < 3; i++)
			{
				var result = Save(bela, Edit(bela, t => { t.Tasks[1].Fields[TaskField.Title] = ("b" + i); }));

				IsTrue(result.MergedSession != null);
				bela = result.Session;

				var stored = Load(id).Tasklist;

				AreEqual("a b" + i + " anna", Titles(stored));
				AreEqual("kész", stored.Tasks.Single(t => (t.TaskId == 1)).GetText(TaskField.Status));
			}

			// Saves by others which change nothing are not a reason to reload
			bela = Load(id);
			anna = Load(id);
			Save(anna, Edit(anna, t => { t.HeaderXml = SetFileVersion(t.HeaderXml, 77); }));

			var last = Save(bela, Edit(bela, t => { t.Tasks[1].Fields[TaskField.Title] = "B"; }));

			IsTrue(last.MergedSession == null);
			AreEqual("77", Sql("SELECT FileVersion FROM tdl_tasklists WHERE TasklistId = " + id));
			IsTrue(Save(last.Session, last.Session.Tasklist).MergedSession == null);
		}

		static void TestDatabaseConflicts()
		{
			uint id = Create("<TASK ID='1' TITLE='a' COMMENTSTYPE='PLAIN_TEXT'><COMMENTS>x</COMMENTS></TASK>");
			var anna = Load(id);
			var bela = Load(id);

			Save(anna, Edit(anna, t => 
			{
				t.Tasks[0].Fields[TaskField.Title] = "ANNA"; 
				t.Tasks[0].Fields[TaskField.LastModBy] = "Anna";
				t.Tasks[0].Fields[TaskField.Comments] = "x\nanna";
			}));

			var result = Save(bela, Edit(bela, t => 
			{
				t.Tasks[0].Fields[TaskField.Title] = "BÉLA"; 
				t.Tasks[0].Fields[TaskField.Comments] = "béla\nx";
			}), "Béla");

			AreEqual(1, result.Conflicts.Count);
			AreEqual("BÉLA", Titles(Load(id).Tasklist));
			AreEqual("béla\nx\nanna", Load(id).Tasklist.Tasks[0].GetText(TaskField.Comments));
			AreEqual("1 overwritten TITLE ANNA Anna Béla", Sql("SELECT GROUP_CONCAT(CONCAT_WS(' ', TaskId, Kind, Field, LostValue, LostModBy, SavedBy)) FROM tdl_conflicts WHERE TasklistId = " + id));
		}

		// --------------------------------------------------------

		static void TestDatabaseReservedIds()
		{
			// The person who creates the tasklist also continues adding tasks
			var anna = Db(r => r.Create("x", Tasks("<TASK ID='19999'/>"), "Anna")).Session;
			var bela = Load(anna.TasklistId);
			var cili = Load(anna.TasklistId);

			AreEqual(20000u, anna.Tasklist.NextUniqueId);
			AreEqual(21000u, bela.Tasklist.NextUniqueId);
			AreEqual(22000u, cili.Tasklist.NextUniqueId);

			// Inconsistent file
			var tasklist = Tasks("<TASK ID='30000'/>");
			AreEqual(31001u, Load(Db(r => r.Create("x", tasklist, null)).Session.TasklistId).Tasklist.NextUniqueId);

			// Someone working alone can add any number of tasks
			var alone = Load(Create("<TASK ID='1'/>"));

			for (int i = 0; i < 5; i++)
			{
				alone = Save(alone, Edit(alone, t =>
				{
					for (int n = 0; n < 600; n++)
						AddNew(t, "x");
				})).Session;
			}

			IsTrue(Load(alone.TasklistId).Tasklist.NextUniqueId >= (alone.Tasklist.NextUniqueId + 500));
			AreEqual(3001, Load(alone.TasklistId).Tasklist.Tasks.Count);

			// Reloading after a merge must also provide new IDs
			anna = Load(alone.TasklistId);
			bela = Load(alone.TasklistId);
			Save(anna, Edit(anna, t => AddNew(t, "anna")));

			var merged = Save(bela, Edit(bela, t => AddNew(t, "béla"))).MergedSession;

			IsTrue(Load(alone.TasklistId).Tasklist.NextUniqueId >= (merged.Tasklist.NextUniqueId + TaskRepository.ReservedIds));
		}

		static void TestDatabaseIdCollision()
		{
			uint id = Create("<TASK ID='1' TITLE='a'/>");
			var anna = Load(id);
			var bela = Load(id);

			Action<TasklistRecord, string> add = ((t, name) =>
			{
				t.NextUniqueId = 50000;
				AddNew(t, name);
				t.Tasks.Last().Fields[TaskField.CreatedBy] = name;
			});

			Save(anna, Edit(anna, t => add(t, "Anna")));
			Fails(TaskStorageError.TaskIdCollision, () => Save(bela, Edit(bela, t => add(t, "Béla"))));

			AreEqual("a Anna", Titles(Load(id).Tasklist));
			AreEqual("2", Sql("SELECT Revision FROM tdl_tasklists WHERE TasklistId = " + id));
		}

		static void TestDatabaseOverwrite()
		{
			uint id = Create(FullTask + Tree);
			uint other = Create(Tree);
			var bela = Load(id);

			var result = Db(r => r.Overwrite(id, Tasks("<TASK ID='7' TITLE='új'/><TASK ID='2' TITLE='x'/>"), "x"));

			IsSame(result.Session.Tasklist, Load(id).Tasklist);
			IsSame(Tasks(Tree), Load(other).Tasklist);
			AreEqual("új x", Titles(Load(id).Tasklist));

			// Can be continued as usual
			Save(result.Session, Edit(result.Session, t => AddNew(t, "y")));
			AreEqual("új x y", Titles(Load(id).Tasklist));

			// Anyone else still merges
			IsTrue(Save(bela, bela.Tasklist).MergedSession != null);
			AreEqual("új x y", Titles(Load(id).Tasklist));
		}

		static void TestDatabaseDeletedTasklist()
		{
			uint id = Create(FullTask);
			var session = Load(id);

			Sql("DELETE FROM tdl_tasklists WHERE TasklistId = " + id);

			AreEqual("0", Sql("SELECT COUNT(*) FROM tdl_task_values WHERE TasklistId = " + id));
			Fails(TaskStorageError.TasklistNotFound, () => Load(id));
			Fails(TaskStorageError.TasklistNotFound, () => Save(session, session.Tasklist));
		}

		// --------------------------------------------------------

		static void TestDatabaseFailure()
		{
			uint id = Create(FullTask + Tree);
			var session = Load(id);
			var ours = Edit(session, t =>
			{
				t.Tasks.RemoveAll(x => (x.TaskId == 7));
				t.Tasks[0].Fields[TaskField.Title] = "új";
				t.Tasks[0].Tags.Add("FAIL");
			});

			Sql("CREATE TRIGGER fail BEFORE INSERT ON tdl_task_values FOR EACH ROW IF NEW.Value = 'FAIL' THEN SIGNAL SQLSTATE '45000'; END IF");

			try
			{
				Fails(TaskStorageError.Database, () => Save(session, ours));
				IsSame(session.Tasklist, Load(id).Tasklist);
				AreEqual("1", Sql("SELECT Revision FROM tdl_tasklists WHERE TasklistId = " + id));
			}
			finally
			{
				Sql("DROP TRIGGER fail");
			}

			// Try again
			Save(session, ours);
			IsSame(ours, Load(id).Tasklist);
		}

		static void TestDatabaseConnectionLost()
		{
			uint id = Create(FullTask + Tree);
			var session = Load(id);
			var ours = Edit(session, t =>
			{
				t.Tasks.RemoveAll(x => (x.TaskId == 7));
				t.Tasks[0].Tags.Add("SLOW");
			});

			Sql("CREATE TRIGGER slow BEFORE INSERT ON tdl_task_values FOR EACH ROW IF NEW.Value = 'SLOW' THEN DO SLEEP(20); END IF");

			try
			{
				using (var conn = Connect())
				{
					var killer = new Thread(() =>
					{
						for (int i = 0; i < 100; i++)
						{
							Thread.Sleep(100);

							if (Sql("SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE STATE = 'User sleep' AND ID = " + conn.ServerThread) == "1")
							{
								Sql("KILL " + conn.ServerThread);
								break;
							}
						}
					});

					var repository = new TaskRepository(conn);
					killer.Start();

					Fails(TaskStorageError.Database, () => repository.Save(session, ours, "x"));
					killer.Join();
				}

				IsSame(session.Tasklist, Load(id).Tasklist);
			}
			finally
			{
				Sql("DROP TRIGGER slow");
			}

			Save(session, ours);
			IsSame(ours, Load(id).Tasklist);
		}

		static void TestDatabaseUnconfirmedSave()
		{
			uint id = Create(Tree);
			var session = Load(id);
			var ours = Edit(session, t => AddNew(t, "új"));

			// It was saved but we did not find out
			Save(session, ours);
			ours = Edit(ours, t => { t.Tasks.Last().Fields[TaskField.Title] = "újabb"; });

			var result = Save(session, ours);

			IsTrue(result.MergedSession == null);
			IsSame(ours, Load(id).Tasklist);
		}

		static void TestDatabaseTooLarge()
		{
			uint id = Create("<TASK ID='1' TITLE='a'/>");
			var session = Load(id);

			Fails(TaskStorageError.TooLarge, () => Save(session, Edit(session, t => { t.Tasks[0].Fields[TaskField.Title] = new string('x', 70000); })));
			AreEqual("a", Titles(Load(id).Tasklist));

			// Images
			var image = new byte[5000000];
			new Random(6).NextBytes(image);

			var ours = Edit(session, t => { t.Tasks[0].Fields[TaskField.CustomComments] = image; });

			Save(session, ours);
			IsSame(ours, Load(id).Tasklist);

			// More than the server accepts
			long maxPacket = long.Parse(Sql("SELECT @@max_allowed_packet"));

			if (maxPacket <= 100000000)
			{
				session = Load(id);

				ours = Edit(session, t => { });
				ours.Tasks[0].Fields[TaskField.CustomComments] = new byte[maxPacket + 1];

				Fails(TaskStorageError.TooLarge, () => Save(session, ours));
				IsSame(session.Tasklist, Load(id).Tasklist);
			}
		}

		// --------------------------------------------------------

		// Follows the rules in the documentation
		static void TestDatabaseOtherPrograms()
		{
			uint id = Create("<TASK ID='1' TITLE='a'/><TASK ID='2' TITLE='b'/>");
			var session = Load(id);

			using (var conn = new MySqlConnection(s_ConnectionString + ";Allow User Variables=true"))
			{
				conn.Open();

				Sql(conn, "SET @list = " + id);
				Sql(conn, "START TRANSACTION");
				Sql(conn, "SELECT NextUniqueId INTO @task FROM tdl_tasklists WHERE TasklistId = @list FOR UPDATE");
				Sql(conn, "INSERT INTO tdl_tasks (TasklistId, TaskId, ParentTaskId, SiblingIndex, Title) VALUES (@list, @task, 1, 0, 'külső')");
				Sql(conn, "UPDATE tdl_tasks SET Status = 'kész' WHERE TasklistId = @list AND TaskId = 2");
				Sql(conn, "UPDATE tdl_tasklists SET Revision = Revision + 1, NextUniqueId = @task + 1 WHERE TasklistId = @list");
				Sql(conn, "COMMIT");
			}

			var result = Save(session, Edit(session, t => { t.Tasks[1].Fields[TaskField.Title] = "B"; AddNew(t, "c"); }));
			var stored = Load(id).Tasklist;

			AreEqual("a B c külső", Titles(stored));
			AreEqual("kész", stored.Tasks.Single(t => (t.TaskId == 2)).GetText(TaskField.Status));
			AreEqual(0, result.Conflicts.Count);
			IsTrue(result.MergedSession != null);
		}

		static void TestDatabaseDamaged()
		{
			uint id = Create(Tree);
			var session = Load(id);

			// Must be reported rather than losing tasks
			Sql("UPDATE tdl_tasks SET ParentTaskId = 999 WHERE TaskId = 2 AND TasklistId = " + id);
			Fails(TasklistFormatError.BrokenHierarchy, () => Load(id));

			Sql("UPDATE tdl_tasklists SET Revision = Revision + 1 WHERE TasklistId = " + id);
			Fails(TasklistFormatError.BrokenHierarchy, () => Save(session, session.Tasklist));

			Db(r => r.Overwrite(id, Tasks(Tree), "x"));
			IsSame(Tasks(Tree), Load(id).Tasklist);
		}

		static void TestDatabaseThreads()
		{
			const int NumPeople = 6, NumSaves = 12;

			uint id = Create(string.Concat(Enumerable.Range(1, NumPeople).Select(i => "<TASK ID='" + i + "'/>")));
			var errors = new List<Exception>();

			var threads = Enumerable.Range(0, NumPeople).Select(person => new Thread(() =>
			{
				try
				{
					var session = Load(id);

					for (int i = 0; i < NumSaves; i++)
					{
						var result = Save(session, Edit(session, t =>
						{
							AddNew(t, string.Format("{0}-{1}", person, i), (uint)(person + 1));
							t.Tasks.Single(x => (x.TaskId == (person + 1))).Fields[TaskField.Status] = i.ToString();
							t.Tasks.Single(x => (x.TaskId == 1)).Tags.Add(string.Format("{0}-{1}", person, i));
						}));

						// Reload every other time
						session = ((((i % 2) == 0) && (result.MergedSession != null)) ? result.MergedSession : result.Session);
					}
				}
				catch (Exception e)
				{
					lock (errors)
						errors.Add(e);
				}
			})).ToList();

			threads.ForEach(t => t.Start());
			threads.ForEach(t => t.Join());

			if (errors.Count > 0)
				throw errors[0];

			var tasklist = Load(id).Tasklist;

			AreEqual((NumPeople * (NumSaves + 1)), tasklist.Tasks.Count);
			AreEqual((NumPeople * NumSaves), tasklist.Tasks.Select(t => t.GetText(TaskField.Title)).Where(t => (t != null)).Distinct().Count());
			AreEqual((NumPeople * NumSaves), tasklist.Tasks[0].Tags.Count);
			IsTrue(tasklist.Tasks.Take(NumPeople).All(t => (t.GetText(TaskField.Status) == (NumSaves - 1).ToString())));
			AreEqual((1 + (NumPeople * NumSaves)).ToString(), Sql("SELECT Revision FROM tdl_tasklists WHERE TasklistId = " + id));
		}

		static void TestDatabaseLarge()
		{
			var tasklist = Tasks(string.Concat(Enumerable.Range(1, 10000).Select(i => FullTask.Replace("ID='7'", "ID='" + i + "'"))));
			var timer = Stopwatch.StartNew();

			Action<string> report = (name =>
			{
				Console.WriteLine("    {0}: {1} ms", name, timer.ElapsedMilliseconds);
				timer.Restart();
			});

			uint id = Db(r => r.Create("x", tasklist, "x")).Session.TasklistId;
			report("create");

			var anna = Load(id);
			report("load");

			var bela = Load(id);
			var ours = Edit(anna, t => { t.Tasks[5].Fields[TaskField.Title] = "x"; });

			timer.Restart();
			Save(anna, ours);
			report("save one change");

			ours = Edit(bela, t => 
			{ 
				t.Tasks.ForEach(x => x.SiblingIndex++);
				AddNew(t, "első"); 
				t.Tasks.Last().SiblingIndex = 0;
			});

			timer.Restart();
			Save(bela, ours);
			report("save with merge, all tasks moved");

			var stored = Load(id).Tasklist;

			AreEqual("első", stored.GetOrderedTasks()[0].GetText(TaskField.Title));
			AreEqual("x", stored.GetOrderedTasks()[6].GetText(TaskField.Title));
			AreEqual(10001, stored.Tasks.Count);
		}
	}
}
