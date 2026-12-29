using System;
using System.Globalization;

using MySql.Data.MySqlClient;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Creates the database tables
	/// </summary>
	public static class SchemaManager
	{
		public const uint CurrentVersion = 1;

		private const string TableOptions = " ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci";

		// Task attributes must accept whatever TaskField.TryParse accepts,
		// else a tasklist containing such a value could not be saved
		private static readonly string[] Tables = new[]
		{
			@"CREATE TABLE IF NOT EXISTS tdl_tasklists (
				TasklistId      INT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
				Name            VARCHAR(255) NOT NULL,
				Revision        BIGINT UNSIGNED NOT NULL DEFAULT 1,
				ProjectName     TEXT NULL,
				FileFormat      INT UNSIGNED NULL,
				FileVersion     INT UNSIGNED NULL,
				NextUniqueId    INT UNSIGNED NOT NULL DEFAULT 1,
				LastMod         DATETIME(6) NULL,
				HeaderXml       LONGTEXT NOT NULL,
				SavedAt         DATETIME(6) NOT NULL COMMENT 'UTC',
				SavedBy         VARCHAR(255) NULL
			)" + TableOptions,

			@"CREATE TABLE IF NOT EXISTS tdl_tasks (
				TasklistId      INT UNSIGNED NOT NULL,
				TaskId          INT UNSIGNED NOT NULL,
				ParentTaskId    INT UNSIGNED NULL,
				SiblingIndex    INT UNSIGNED NOT NULL,
				RefTaskId       INT UNSIGNED NULL,
				Title           TEXT NULL,
				Status          TEXT NULL,
				AllocatedBy     TEXT NULL,
				CreatedBy       TEXT NULL,
				LastModBy       TEXT NULL,
				VersionText     TEXT NULL,
				ExternalId      TEXT NULL,
				Icon            TEXT NULL,
				Priority        BIGINT NULL,
				Risk            BIGINT NULL,
				PercentDone     BIGINT NULL,
				Flag            BIGINT NULL,
				Locked          BIGINT NULL,
				Color           BIGINT NULL,
				Cost            DOUBLE NULL,
				CostIsRate      TINYINT NULL,
				TimeEstimate    DOUBLE NULL,
				TimeEstUnits    TEXT NULL,
				TimeSpent       DOUBLE NULL,
				TimeSpentUnits  TEXT NULL,
				StartDate       DATETIME(6) NULL,
				DueDate         DATETIME(6) NULL,
				DoneDate        DATETIME(6) NULL,
				CreationDate    DATETIME(6) NULL,
				LastMod         DATETIME(6) NULL,
				CommentsType    TEXT NULL,
				Comments        LONGTEXT NULL,
				CustomComments  LONGBLOB NULL,
				RecurrenceXml   TEXT NULL,
				ExtraXml        LONGTEXT NULL,
				PRIMARY KEY (TasklistId, TaskId),
				KEY ix_tasks_parent (TasklistId, ParentTaskId, SiblingIndex),
				KEY ix_tasks_due (TasklistId, DueDate),
				CONSTRAINT fk_tasks_list FOREIGN KEY (TasklistId)
					REFERENCES tdl_tasklists (TasklistId) ON DELETE CASCADE
			)" + TableOptions,

			@"CREATE TABLE IF NOT EXISTS tdl_task_values (
				TasklistId      INT UNSIGNED NOT NULL,
				TaskId          INT UNSIGNED NOT NULL,
				Kind            ENUM('person','category','tag','filelink') NOT NULL,
				Pos             INT UNSIGNED NOT NULL,
				Value           TEXT NOT NULL,
				PRIMARY KEY (TasklistId, TaskId, Kind, Pos),
				KEY ix_values (TasklistId, Kind, Value(100)),
				CONSTRAINT fk_values_task FOREIGN KEY (TasklistId, TaskId)
					REFERENCES tdl_tasks (TasklistId, TaskId) ON DELETE CASCADE
			)" + TableOptions,

			@"CREATE TABLE IF NOT EXISTS tdl_task_dependencies (
				TasklistId      INT UNSIGNED NOT NULL,
				TaskId          INT UNSIGNED NOT NULL,
				Pos             INT UNSIGNED NOT NULL,
				DependsOn       TEXT NOT NULL,
				LeadInDays      INT NULL,
				PRIMARY KEY (TasklistId, TaskId, Pos),
				CONSTRAINT fk_deps_task FOREIGN KEY (TasklistId, TaskId)
					REFERENCES tdl_tasks (TasklistId, TaskId) ON DELETE CASCADE
			)" + TableOptions,

			// IDs are case-sensitive
			@"CREATE TABLE IF NOT EXISTS tdl_task_custom_values (
				TasklistId      INT UNSIGNED NOT NULL,
				TaskId          INT UNSIGNED NOT NULL,
				AttribId        VARCHAR(191) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
				Value           LONGTEXT NOT NULL,
				PRIMARY KEY (TasklistId, TaskId, AttribId),
				CONSTRAINT fk_custom_task FOREIGN KEY (TasklistId, TaskId)
					REFERENCES tdl_tasks (TasklistId, TaskId) ON DELETE CASCADE
			)" + TableOptions,

			@"CREATE TABLE IF NOT EXISTS tdl_conflicts (
				ConflictId      BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
				TasklistId      INT UNSIGNED NOT NULL,
				TaskId          INT UNSIGNED NULL,
				Kind            ENUM('overwritten','appended') NOT NULL,
				Field           VARCHAR(255) NOT NULL,
				LostValue       LONGTEXT NULL,
				LostFormat      VARCHAR(255) NULL,
				LostModBy       TEXT NULL,
				SavedBy         VARCHAR(255) NULL,
				SavedAt         DATETIME(6) NOT NULL COMMENT 'UTC',
				KEY ix_conflicts_task (TasklistId, TaskId),
				CONSTRAINT fk_conflicts_list FOREIGN KEY (TasklistId)
					REFERENCES tdl_tasklists (TasklistId) ON DELETE CASCADE
			)" + TableOptions,

			// Last, because its content marks the others as complete
			@"CREATE TABLE IF NOT EXISTS tdl_schema (
				Version         INT UNSIGNED NOT NULL PRIMARY KEY,
				AppliedAt       DATETIME(6) NOT NULL COMMENT 'UTC'
			)" + TableOptions,
		};

		// --------------------------------------------------------

		/// <summary>
		/// Creates the tables if they do not exist. Only this requires the CREATE privilege.
		/// </summary>
		public static void Prepare(MySqlConnection conn)
		{
			try
			{
				if (CheckVersion(conn))
					return;

				// Someone else may be doing the same
				const string Lock = "CONCAT('tdl_schema_', MD5(DATABASE()))";

				if (Convert.ToInt64(Query(conn, "SELECT IFNULL(GET_LOCK(" + Lock + ", 30), 0)")) != 1)
					throw new TaskStorageException(TaskStorageError.Busy, "The database is being prepared by someone else");

				try
				{
					if (CheckVersion(conn))
						return;

					foreach (var table in Tables)
						Query(conn, table);

					Query(conn, string.Format(CultureInfo.InvariantCulture,
											  "INSERT INTO tdl_schema (Version, AppliedAt) VALUES ({0}, UTC_TIMESTAMP(6))",
											  CurrentVersion));
				}
				finally
				{
					// Also released when the connection is lost
					if (conn.State == System.Data.ConnectionState.Open)
						Query(conn, "SELECT RELEASE_LOCK(" + Lock + ")");
				}
			}
			catch (TaskStorageException)
			{
				throw;
			}
			catch (Exception e)
			{
				throw TaskStorageException.From(e);
			}
		}

		// Returns false if the tables have yet to be created
		private static bool CheckVersion(MySqlConnection conn)
		{
			var exists = Query(conn, "SELECT COUNT(*) FROM information_schema.TABLES " +
									 "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'tdl_schema'");

			if (Convert.ToInt64(exists) == 0)
				return false;

			long version = Convert.ToInt64(Query(conn, "SELECT IFNULL(MAX(Version), 0) FROM tdl_schema"));

			if (version > CurrentVersion)
			{
				throw new TaskStorageException(TaskStorageError.NewerSchema,
											   "The database requires a later version of this plugin");
			}

			return (version == CurrentVersion);
		}

		private static object Query(MySqlConnection conn, string sql)
		{
			using (var command = new MySqlCommand(sql, conn))
				return command.ExecuteScalar();
		}
	}
}
