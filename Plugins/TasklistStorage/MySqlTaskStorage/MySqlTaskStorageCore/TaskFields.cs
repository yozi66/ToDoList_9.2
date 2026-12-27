using System;
using System.Collections.Generic;
using System.Globalization;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	public enum FieldType
	{
		Text,		// string
		Integer,	// long
		Number,		// double
		Date,		// DateTime (local time, microsecond precision)
		Cost,		// CostValue
		Binary,		// byte[], base64 encoded in the XML
	}

	////////////////////////////////////////////////////////////////////////

	public struct CostValue
	{
		public readonly double Amount;
		public readonly bool IsRate;

		public CostValue(double amount, bool isRate)
		{
			Amount = amount;
			IsRate = isRate;
		}
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// A single-valued task attribute that is stored in its own database column
	/// </summary>
	public class TaskField
	{
		public readonly string XmlName;
		public readonly FieldType Type;
		public readonly bool IsElement; // else attribute

		private TaskField(string xmlName, FieldType type, bool isElement = false)
		{
			XmlName = xmlName;
			Type = type;
			IsElement = isElement;
		}

		public override string ToString() { return XmlName; }

		// --------------------------------------------------------
		// Names are from Core\Interfaces\TasklistSchemaDef.h

		public static readonly TaskField Title			= new TaskField("TITLE", FieldType.Text);
		public static readonly TaskField Status			= new TaskField("STATUS", FieldType.Text);
		public static readonly TaskField AllocatedBy	= new TaskField("ALLOCATEDBY", FieldType.Text);
		public static readonly TaskField CreatedBy		= new TaskField("CREATEDBY", FieldType.Text);
		public static readonly TaskField LastModBy		= new TaskField("LASTMODBY", FieldType.Text);
		public static readonly TaskField Version		= new TaskField("VERSION", FieldType.Text);
		public static readonly TaskField ExternalId		= new TaskField("EXTERNALID", FieldType.Text);
		public static readonly TaskField Icon			= new TaskField("ICONINDEX", FieldType.Text);
		public static readonly TaskField Priority		= new TaskField("PRIORITY", FieldType.Integer);
		public static readonly TaskField Risk			= new TaskField("RISK", FieldType.Integer);
		public static readonly TaskField PercentDone	= new TaskField("PERCENTDONE", FieldType.Integer);
		public static readonly TaskField Flag			= new TaskField("FLAG", FieldType.Integer);
		public static readonly TaskField Lock			= new TaskField("LOCK", FieldType.Integer);
		public static readonly TaskField Color			= new TaskField("COLOR", FieldType.Integer);
		public static readonly TaskField Cost			= new TaskField("COST", FieldType.Cost);
		public static readonly TaskField TimeEstimate	= new TaskField("TIMEESTIMATE", FieldType.Number);
		public static readonly TaskField TimeEstUnits	= new TaskField("TIMEESTUNITS", FieldType.Text);
		public static readonly TaskField TimeSpent		= new TaskField("TIMESPENT", FieldType.Number);
		public static readonly TaskField TimeSpentUnits	= new TaskField("TIMESPENTUNITS", FieldType.Text);
		public static readonly TaskField StartDate		= new TaskField("STARTDATE", FieldType.Date);
		public static readonly TaskField DueDate		= new TaskField("DUEDATE", FieldType.Date);
		public static readonly TaskField DoneDate		= new TaskField("DONEDATE", FieldType.Date);
		public static readonly TaskField CreationDate	= new TaskField("CREATIONDATE", FieldType.Date);
		public static readonly TaskField LastMod		= new TaskField("LASTMOD", FieldType.Date);
		public static readonly TaskField CommentsType	= new TaskField("COMMENTSTYPE", FieldType.Text);
		public static readonly TaskField Comments		= new TaskField("COMMENTS", FieldType.Text, true);
		public static readonly TaskField CustomComments	= new TaskField("CUSTOMCOMMENTS", FieldType.Binary, true);

		public static readonly IList<TaskField> All = Array.AsReadOnly(new[]
		{
			Title, Status, AllocatedBy, CreatedBy, LastModBy, Version, ExternalId, Icon,
			Priority, Risk, PercentDone, Flag, Lock, Color, Cost,
			TimeEstimate, TimeEstUnits, TimeSpent, TimeSpentUnits,
			StartDate, DueDate, DoneDate, CreationDate, LastMod,
			CommentsType, Comments, CustomComments,
		});

		// --------------------------------------------------------

		/// <summary>
		/// Returns false if the text cannot be represented by this field without 
		/// losing information, in which case the caller must preserve the original
		/// </summary>
		public bool TryParse(string text, out object value)
		{
			value = null;

			switch (Type)
			{
			case FieldType.Text:
				value = text;
				break;

			case FieldType.Integer:
				{
					long number;

					// All integer attributes are 32-bit, signed or unsigned
					if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number) &&
						(number >= int.MinValue) && (number <= uint.MaxValue))
					{
						value = number;
					}
				}
				break;

			case FieldType.Number:
				{
					double number;

					if (TryParseNumber(text, out number))
						value = number;
				}
				break;

			case FieldType.Cost:
				{
					bool isRate = text.StartsWith("@", StringComparison.Ordinal);
					double amount;

					if (TryParseNumber(isRate ? text.Substring(1) : text, out amount))
						value = new CostValue(amount, isRate);
				}
				break;

			case FieldType.Date:
				{
					decimal days;
					DateTime date;

					if (TryParseDecimal(text, out days) && OleDate.TryParse(days, out date))
						value = date;
				}
				break;

			case FieldType.Binary:
				try
				{
					value = Convert.FromBase64String(text);
				}
				catch (FormatException)
				{
				}
				break;
			}

			return (value != null);
		}

		public string Format(object value)
		{
			switch (Type)
			{
			case FieldType.Text:
				return (string)value;

			case FieldType.Integer:
				return ((long)value).ToString(CultureInfo.InvariantCulture);

			case FieldType.Number:
				return FormatNumber((double)value);

			case FieldType.Cost:
				{
					var cost = (CostValue)value;
					return ((cost.IsRate ? "@" : "") + FormatNumber(cost.Amount));
				}

			case FieldType.Date:
				return OleDate.Format((DateTime)value);

			case FieldType.Binary:
				return Convert.ToBase64String((byte[])value);
			}

			throw new InvalidOperationException("Unknown field type");
		}

		// --------------------------------------------------------

		// The application writes numbers with up to 8 decimals. Costs 
		// may have been written with the user's own decimal separator
		private static bool TryParseDecimal(string text, out decimal number)
		{
			if (text.IndexOf('.') == -1)
				text = text.Replace(',', '.');

			return decimal.TryParse(text,
									NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
									CultureInfo.InvariantCulture,
									out number);
		}

		private static bool TryParseNumber(string text, out double number)
		{
			number = 0;
			decimal exact;

			if (!TryParseDecimal(text, out exact))
				return false;

			number = (double)exact;

			// Reject anything a double cannot hold to 8 decimals
			decimal check;

			return (TryParseDecimal(FormatNumber(number), out check) && 
					(check == Math.Round(exact, 8)));
		}

		private static string FormatNumber(double number)
		{
			// 'R' because 'F8' alone is limited to 15 significant digits
			decimal exact;

			if (decimal.TryParse(number.ToString("R", CultureInfo.InvariantCulture),
								 NumberStyles.Float,
								 CultureInfo.InvariantCulture,
								 out exact))
			{
				return exact.ToString("F8", CultureInfo.InvariantCulture);
			}

			return number.ToString("F8", CultureInfo.InvariantCulture);
		}
	}

	////////////////////////////////////////////////////////////////////////

	/// <summary>
	/// Converts between days since 30/12/1899 and DateTime. 
	/// DateTime.From/ToOADate are not used because they round to 
	/// milliseconds which is too coarse for the 8 decimals in the XML
	/// </summary>
	public static class OleDate
	{
		private static readonly DateTime Epoch = new DateTime(1899, 12, 30);

		private const decimal MicrosecondsPerDay = 86400000000m;
		private const long TicksPerMicrosecond = 10;

		public static bool TryParse(decimal days, out DateTime date)
		{
			date = DateTime.MinValue;

			// Zero and below means 'no date'; the maximum is 31/12/9999
			if ((days <= 0) || (days >= 2958466))
				return false;

			long microseconds = (long)Math.Round(days * MicrosecondsPerDay);

			// Rounding up may reach the year 10000
			if (microseconds > ((DateTime.MaxValue.Ticks - Epoch.Ticks) / TicksPerMicrosecond))
				return false;

			date = Epoch.AddTicks(microseconds * TicksPerMicrosecond);
			return true;
		}

		public static string Format(DateTime date)
		{
			decimal microseconds = ((date.Ticks - Epoch.Ticks) / TicksPerMicrosecond);

			return (microseconds / MicrosecondsPerDay).ToString("F8", CultureInfo.InvariantCulture);
		}
	}
}
