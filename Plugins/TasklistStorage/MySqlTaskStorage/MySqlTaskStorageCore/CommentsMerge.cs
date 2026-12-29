using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Merges task comments, including those in the native format of a content control.
	/// The format, native content and plain text are only meaningful together.
	/// </summary>
	internal static class CommentsMerge
	{
		// From the respective content controls
		public const string PlainText	= "PLAIN_TEXT";
		public const string RichText	= "849CF988-79FE-418A-A40D-01FE3AFCAB2C";
		public const string Html		= "FE0B6B6E-2B61-4AEB-AA0D-98DBE5942F02";
		public const string Markdown	= "BAA4E079-268B-4B9B-B7C8-6D15CCF058A2";

		// Precedes text that had to be added to the end
		private const string AddedPrefix = "--- ";

		private class Content
		{
			public string Format;
			public string Text;
			public byte[] Native;

			public Content(TaskRecord task)
			{
				Format = (task.GetText(TaskField.CommentsType) ?? "").ToUpperInvariant();
				Text = (task.GetText(TaskField.Comments) ?? "");

				object native;
				task.Fields.TryGetValue(TaskField.CustomComments, out native);

				Native = ((byte[])native ?? new byte[0]);
			}

			public bool HasNative { get { return (Native.Length > 0); } }
			public bool IsEmpty { get { return (!HasNative && string.IsNullOrWhiteSpace(Text)); } }

			public bool Matches(Content other)
			{
				return ((Format == other.Format) && (Text == other.Text) && Native.SequenceEqual(other.Native));
			}

			public string NativeText { get { return Encoding.Unicode.GetString(Native).TrimEnd('\0'); } }
		}

		// --------------------------------------------------------

		/// <summary>
		/// 'merged' already holds our comments
		/// </summary>
		public static void Merge(TaskRecord original, TaskRecord ours, TaskRecord theirs, TaskRecord merged, List<MergeConflict> conflicts)
		{
			var before = new Content(original);
			var our = new Content(ours);
			var their = new Content(theirs);

			if (our.Matches(their) || their.Matches(before))
				return;

			// Keep changed comments over deleted ones
			if (our.Matches(before) || our.IsEmpty)
			{
				CopyFields(theirs, merged);
				return;
			}

			if (their.IsEmpty)
				return;

			bool overlapped = false;

			if ((our.Format == their.Format) && TryMergeInPlace(before, our, their, merged, ref overlapped))
			{
				if (overlapped)
					conflicts.Add(new MergeConflict(MergeConflictKind.KeptBoth, theirs, TaskField.Comments.XmlName, null));

				return;
			}

			// Retain our formatting and append whatever text they added
			var added = TextMerge.GetAddedLines(before.Text, our.Text, their.Text);
			var kind = MergeConflictKind.Overwritten;

			if ((added.Count > 0) && TryAppend(our, AddHeading(added, theirs), merged))
				kind = MergeConflictKind.Appended;

			// Their formatting has been lost regardless
			if (their.HasNative)
			{
				conflicts.Add(new MergeConflict(kind, theirs, TaskField.CustomComments.XmlName, 
												theirs.GetText(TaskField.CustomComments), their.Format));
			}
			else
			{
				conflicts.Add(new MergeConflict(kind, theirs, TaskField.Comments.XmlName, their.Text, their.Format));
			}
		}

		// --------------------------------------------------------

		private static void CopyFields(TaskRecord from, TaskRecord to)
		{
			foreach (var field in new[] { TaskField.CommentsType, TaskField.Comments, TaskField.CustomComments })
			{
				object value;

				if (from.Fields.TryGetValue(field, out value))
					to.Fields[field] = value;
				else
					to.Fields.Remove(field);
			}
		}

		private static bool TryMergeInPlace(Content before, Content our, Content their, TaskRecord merged, ref bool overlapped)
		{
			bool textOverlapped;

			if (!our.HasNative && !their.HasNative)
			{
				merged.Fields[TaskField.Comments] = TextMerge.MergeLines(before.Text, our.Text, their.Text, out overlapped);
				return true;
			}

			if (!our.HasNative || !their.HasNative)
				return false;

			// If the format has just been changed then there is no common ancestor
			string beforeNative = ((before.Format == our.Format) ? before.NativeText : "");
			string native;

			switch (our.Format)
			{
			case Markdown:
				native = TextMerge.MergeLines(beforeNative, our.NativeText, their.NativeText, out overlapped);
				break;

			case Html:
				native = TextMerge.TryMergeHtml(beforeNative, our.NativeText, their.NativeText);

				if (native == null)
					return false;
				break;

			default:
				return false;
			}

			merged.Fields[TaskField.CustomComments] = Encoding.Unicode.GetBytes(native);

			// The content control will regenerate this when the comments are next edited
			merged.Fields[TaskField.Comments] = TextMerge.MergeLines(before.Text, our.Text, their.Text, out textOverlapped);
			return true;
		}

		private static List<string> AddHeading(List<string> lines, TaskRecord theirs)
		{
			var name = theirs.GetText(TaskField.LastModBy);

			// Will already have a heading if it was added by a previous merge
			if (!string.IsNullOrWhiteSpace(name) && !lines[0].StartsWith(AddedPrefix, StringComparison.Ordinal))
				lines.Insert(0, AddedPrefix + name);

			return lines;
		}

		private static bool TryAppend(Content our, List<string> lines, TaskRecord merged)
		{
			if (our.HasNative)
			{
				byte[] native;

				switch (our.Format)
				{
				case Markdown:
					native = Encoding.Unicode.GetBytes(our.NativeText + "\n\n" + string.Join("\n\n", lines));
					break;

				case Html:
					native = Encoding.Unicode.GetBytes(our.NativeText + 
							 string.Concat(lines.Select(l => ("<p>" + WebUtility.HtmlEncode(l) + "</p>"))));
					break;

				case RichText:
					native = AppendRtf(our.Native, lines);
					break;

				default: // Spreadsheet, etc
					native = null;
					break;
				}

				if (native == null)
					return false;

				merged.Fields[TaskField.CustomComments] = native;
			}

			string newLine = (our.Text.Contains("\r\n") ? "\r\n" : "\n");
			merged.Fields[TaskField.Comments] = (our.Text.TrimEnd('\r', '\n') + newLine + string.Join(newLine, lines));

			return true;
		}

		// --------------------------------------------------------
		// RTF is 8-bit text

		private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

		private static byte[] AppendRtf(byte[] native, List<string> lines)
		{
			string rtf = GetRtf(native);

			if (rtf == null)
				return null;

			int end = rtf.LastIndexOf('}');

			if (end == -1)
				return null;

			var added = new StringBuilder();

			foreach (var line in lines)
			{
				added.Append(@"\par\pard\plain\f0\fs20 ");

				foreach (char c in line)
				{
					if ((c == '\\') || (c == '{') || (c == '}'))
						added.Append('\\').Append(c);
					else if (c == '\t')
						added.Append(@"\tab ");
					else if ((c >= ' ') && (c < 127))
						added.Append(c);
					else
						added.Append(@"\u").Append((short)c).Append('?');
				}
			}

			// The content control also accepts uncompressed RTF
			return Latin1.GetBytes(rtf.Insert(end, added.ToString()));
		}

		// See CRTFContentControl::GetContent and Compression::Compress
		private static string GetRtf(byte[] native)
		{
			const string Signature = @"{\rtf";
			const int HeaderSize = (4 + 2); // Original length, zlib header

			string rtf = Latin1.GetString(native);

			if (!rtf.StartsWith(Signature, StringComparison.Ordinal))
			{
				if (native.Length <= HeaderSize)
					return null;

				try
				{
					using (var input = new MemoryStream(native, HeaderSize, native.Length - HeaderSize))
					using (var inflated = new DeflateStream(input, CompressionMode.Decompress))
					using (var output = new MemoryStream())
					{
						inflated.CopyTo(output);
						rtf = Latin1.GetString(output.ToArray());
					}
				}
				catch (IOException)
				{
					return null;
				}
				catch (InvalidDataException)
				{
					return null;
				}
			}

			return (rtf.StartsWith(Signature, StringComparison.Ordinal) ? rtf.TrimEnd('\0') : null);
		}
	}
}
