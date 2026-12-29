using System;

using MySql.Data.MySqlClient;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	public enum TaskStorageError
	{
		Database,			// See InnerException
		TasklistNotFound,	// Most likely deleted by someone else
		NewerSchema,		// Written by a later version of this plugin
		TooLarge,			// A value exceeds what the server accepts
		Busy,				// Someone else is taking too long to save
		TaskIdCollision,	// Two different new tasks have been given the same ID
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// Whenever this is thrown the database is as it was beforehand, except that 
	/// if the connection was lost at the very end the changes may have been saved. 
	/// It is always safe to try again with the same TasklistSession.
	/// </summary>
	public class TaskStorageException : Exception
	{
		public readonly TaskStorageError Error;

		public TaskStorageException(TaskStorageError error, string message, Exception inner = null)
			: base(message, inner)
		{
			Error = error;
		}

		// --------------------------------------------------------

		internal static TaskStorageException From(Exception e)
		{
			for (var inner = e; inner != null; inner = inner.InnerException)
			{
				var mysql = (inner as MySqlException);

				if (mysql == null)
					continue;

				switch (mysql.Number)
				{
				case (int)MySqlErrorCode.LockWaitTimeout:
				case (int)MySqlErrorCode.LockDeadlock:
					return new TaskStorageException(TaskStorageError.Busy, "The tasklist is in use by someone else", e);

				case (int)MySqlErrorCode.PacketTooLarge:
				case (int)MySqlErrorCode.DataTooLong:
					return new TaskStorageException(TaskStorageError.TooLarge, mysql.Message, e);
				}
			}

			return new TaskStorageException(TaskStorageError.Database, e.Message, e);
		}
	}
}
