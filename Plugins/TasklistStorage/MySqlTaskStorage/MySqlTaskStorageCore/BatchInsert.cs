using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using MySql.Data.MySqlClient;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Inserts many rows with few round-trips to the server
	/// </summary>
	internal class BatchInsert
	{
		private const int MaxRows = 50;

		private readonly Func<string, MySqlCommand> m_CreateCommand;
		private readonly string m_Table;
		private readonly string[] m_Columns;
		private readonly bool m_Replace;
		private readonly long m_MaxSize;

		private readonly List<object[]> m_Rows = new List<object[]>();
		private long m_Size = 0;

		// --------------------------------------------------------

		/// <param name="replace">Overwrite rows which already exist, rather than fail</param>
		/// <param name="maxSize">Approximate size of a statement, in bytes</param>
		public BatchInsert(Func<string, MySqlCommand> createCommand, string table, string[] columns, bool replace, long maxSize)
		{
			m_CreateCommand = createCommand;
			m_Table = table;
			m_Columns = columns;
			m_Replace = replace;
			m_MaxSize = maxSize;
		}

		public void Add(params object[] values)
		{
			if (values.Length != m_Columns.Length)
				throw new ArgumentException("Wrong number of values for " + m_Table);

			long size = values.Sum(v => GetSize(v));

			if ((m_Size + size) > m_MaxSize)
				Flush();

			m_Rows.Add(values);
			m_Size += size;

			if ((m_Rows.Count >= MaxRows) || (m_Size > m_MaxSize))
				Flush();
		}

		public void Flush()
		{
			if (m_Rows.Count == 0)
				return;

			var sql = new StringBuilder();

			sql.AppendFormat("INSERT INTO {0} ({1}) VALUES ", m_Table, string.Join(", ", m_Columns));

			using (var command = m_CreateCommand(string.Empty))
			{
				int param = 0;

				for (int row = 0; row < m_Rows.Count; row++)
				{
					sql.Append((row == 0) ? "(" : ", (");

					for (int col = 0; col < m_Columns.Length; col++)
					{
						string name = ("@p" + (param++).ToString(CultureInfo.InvariantCulture));

						sql.Append((col == 0) ? "" : ", ").Append(name);
						command.Parameters.AddWithValue(name, m_Rows[row][col] ?? DBNull.Value);
					}

					sql.Append(")");
				}

				if (m_Replace)
				{
					sql.Append(" ON DUPLICATE KEY UPDATE ");
					sql.Append(string.Join(", ", m_Columns.Select(c => string.Format("{0} = VALUES({0})", c))));
				}

				command.CommandText = sql.ToString();
				command.ExecuteNonQuery();
			}

			m_Rows.Clear();
			m_Size = 0;
		}

		private static long GetSize(object value)
		{
			// Allow for UTF-8 and escaping
			if (value is string)
				return (3L * ((string)value).Length);

			if (value is byte[])
				return (2L * ((byte[])value).Length);

			return 10;
		}
	}
}
