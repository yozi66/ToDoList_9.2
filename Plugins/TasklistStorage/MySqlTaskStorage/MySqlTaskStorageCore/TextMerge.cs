using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

////////////////////////////////////////////////////////////////////////////

namespace MySqlTaskStorage
{
	/// <summary>
	/// Three-way merge of text. Never discards anything that either side has written: 
	/// where both have changed the same passage, both versions are kept.
	/// </summary>
	public static class TextMerge
	{
		/// <param name="overlapped">Set if both sides changed the same passage</param>
		public static string MergeLines(string original, string ours, string theirs, out bool overlapped)
		{
			overlapped = false;

			if ((ours == theirs) || (theirs == original))
				return ours;

			if (ours == original)
				return theirs;

			var merged = MergeTokens(SplitLines(original), SplitLines(ours), SplitLines(theirs), true, ref overlapped);

			return string.Join(ours.Contains("\r\n") ? "\r\n" : "\n", merged);
		}

		/// <summary>
		/// Returns null if the changes overlap, or if the result might be malformed
		/// </summary>
		public static string TryMergeHtml(string original, string ours, string theirs)
		{
			bool overlapped = false;
			var merged = string.Concat(MergeTokens(SplitHtml(original), SplitHtml(ours), SplitHtml(theirs), false, ref overlapped));

			return ((overlapped || !IsBalancedHtml(merged)) ? null : merged);
		}

		/// <summary>
		/// The non-blank lines of 'theirs' which are neither in the original nor in 'ours'
		/// </summary>
		public static List<string> GetAddedLines(string original, string ours, string theirs)
		{
			var originalLines = SplitLines(original);
			var known = new HashSet<string>(SplitLines(ours));

			return GetEdits(originalLines, SplitLines(theirs))
					.SelectMany(e => e.Tokens)
					.Where(l => !string.IsNullOrWhiteSpace(l) && !known.Contains(l))
					.ToList();
		}

		public static string[] SplitLines(string text)
		{
			if (text.Length == 0)
				return new string[0];

			return text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
		}

		// --------------------------------------------------------

		private class Edit // Replaces original tokens [Start, End) 
		{
			public int Start, End;
			public string[] Tokens;

			public bool IsInsertion { get { return (Start == End); } }

			public bool Overlaps(int start, int end)
			{
				if (IsInsertion)
					return ((start < Start) && (Start < end));

				if (start == end)
					return ((Start < start) && (start < End));

				return (Math.Max(start, Start) < Math.Min(end, End));
			}
		}

		private static List<string> MergeTokens(string[] original, string[] ours, string[] theirs, bool wantSentences, ref bool overlapped)
		{
			var ourEdits = new Queue<Edit>(GetEdits(original, ours));
			var theirEdits = new Queue<Edit>(GetEdits(original, theirs));

			var merged = new List<string>();
			int pos = 0;

			while ((ourEdits.Count > 0) || (theirEdits.Count > 0))
			{
				// Gather all the edits which overlap with the next one
				var ourGroup = new List<Edit>();
				var theirGroup = new List<Edit>();

				bool oursFirst = ((theirEdits.Count == 0) || ((ourEdits.Count > 0) && ComesFirst(ourEdits.Peek(), theirEdits.Peek())));
				var first = (oursFirst ? ourEdits : theirEdits).Dequeue();

				(oursFirst ? ourGroup : theirGroup).Add(first);

				int start = first.Start, end = first.End;

				// Both inserting at the same place
				if (first.IsInsertion && oursFirst && (theirEdits.Count > 0) && theirEdits.Peek().IsInsertion && (theirEdits.Peek().Start == start))
				{
					theirGroup.Add(theirEdits.Dequeue());
				}

				while (TakeOverlapping(ourEdits, ourGroup, ref start, ref end) ||
					   TakeOverlapping(theirEdits, theirGroup, ref start, ref end))
				{
				}

				merged.AddRange(original.Skip(pos).Take(start - pos));
				pos = end;

				if (theirGroup.Count == 0)
				{
					merged.AddRange(Apply(original, start, end, ourGroup));
				}
				else if (ourGroup.Count == 0)
				{
					merged.AddRange(Apply(original, start, end, theirGroup));
				}
				else
				{
					merged.AddRange(MergeOverlap(original.Skip(start).Take(end - start).ToArray(),
												 Apply(original, start, end, ourGroup),
												 Apply(original, start, end, theirGroup),
												 wantSentences, 
												 ref overlapped));
				}
			}

			merged.AddRange(original.Skip(pos));
			return merged;
		}

		private static bool ComesFirst(Edit ours, Edit theirs)
		{
			if (ours.Start != theirs.Start)
				return (ours.Start < theirs.Start);

			return (ours.IsInsertion || !theirs.IsInsertion);
		}

		private static bool TakeOverlapping(Queue<Edit> edits, List<Edit> group, ref int start, ref int end)
		{
			if ((edits.Count == 0) || !edits.Peek().Overlaps(start, end))
				return false;

			var edit = edits.Dequeue();

			start = Math.Min(start, edit.Start);
			end = Math.Max(end, edit.End);
			group.Add(edit);

			return true;
		}

		private static string[] Apply(string[] original, int start, int end, List<Edit> edits)
		{
			var result = new List<string>();

			foreach (var edit in edits)
			{
				result.AddRange(original.Skip(start).Take(edit.Start - start));
				result.AddRange(edit.Tokens);
				start = edit.End;
			}

			result.AddRange(original.Skip(start).Take(end - start));
			return result.ToArray();
		}

		private static IEnumerable<string> MergeOverlap(string[] original, string[] ours, string[] theirs, bool wantSentences, ref bool overlapped)
		{
			if (ours.SequenceEqual(theirs))
				return ours;

			// Two insertions at the same place is not a conflict
			if (original.Length == 0)
				return Union(ours, theirs);

			// What one has deleted and the other changed, is kept
			if (ours.Length == 0)
				return theirs;

			if (theirs.Length == 0)
				return ours;

			// See if they are different sentences of the same paragraph
			if (wantSentences && (original.Length == 1) && (ours.Length == 1) && (theirs.Length == 1))
			{
				bool sentencesOverlap = false;
				var sentences = MergeTokens(SplitSentences(original[0]), SplitSentences(ours[0]), SplitSentences(theirs[0]), false, ref sentencesOverlap);

				if (!sentencesOverlap)
					return new[] { string.Concat(sentences) };
			}

			overlapped = true;
			return Union(ours, theirs);
		}

		// Everything from both, but whatever they have in common only once
		private static IEnumerable<string> Union(string[] ours, string[] theirs)
		{
			var result = new List<string>();
			int ourPos = 0, theirPos = 0;

			foreach (var match in GetMatches(ours, theirs, false))
			{
				result.AddRange(ours.Skip(ourPos).Take(match.Item1 - ourPos));
				result.AddRange(theirs.Skip(theirPos).Take(match.Item2 - theirPos));
				result.Add(ours[match.Item1]);

				ourPos = (match.Item1 + 1);
				theirPos = (match.Item2 + 1);
			}

			result.AddRange(ours.Skip(ourPos));
			result.AddRange(theirs.Skip(theirPos));

			return result;
		}

		// --------------------------------------------------------

		private static List<Edit> GetEdits(string[] original, string[] changed)
		{
			var edits = new List<Edit>();
			int originalPos = 0, changedPos = 0;

			var matches = GetMatches(original, changed, true);
			matches.Add(Tuple.Create(original.Length, changed.Length));

			foreach (var match in matches)
			{
				int numRemoved = (match.Item1 - originalPos);
				int numAdded = (match.Item2 - changedPos);

				if (numRemoved == numAdded)
				{
					// Most likely the same passages reworded, so treat 
					// individually to minimise overlaps with the other side
					for (int i = 0; i < numRemoved; i++)
					{
						edits.Add(new Edit()
						{
							Start = (originalPos + i),
							End = (originalPos + i + 1),
							Tokens = new[] { changed[changedPos + i] }
						});
					}
				}
				else
				{
					edits.Add(new Edit()
					{
						Start = originalPos,
						End = match.Item1,
						Tokens = changed.Skip(changedPos).Take(numAdded).ToArray()
					});
				}

				originalPos = (match.Item1 + 1);
				changedPos = (match.Item2 + 1);
			}

			return edits;
		}

		private const long MaxComparisons = 4000000;

		// Longest common subsequence, as pairs of indices
		private static List<Tuple<int, int>> GetMatches(string[] a, string[] b, bool matchBlanks)
		{
			Func<int, int, bool> same = (i, j) => 
				((a[i] == b[j]) && (matchBlanks || !string.IsNullOrWhiteSpace(a[i])));

			var matches = new List<Tuple<int, int>>();
			int start = 0, endA = a.Length, endB = b.Length;

			while ((start < endA) && (start < endB) && same(start, start))
			{
				matches.Add(Tuple.Create(start, start));
				start++;
			}

			while ((endA > start) && (endB > start) && same(endA - 1, endB - 1))
			{
				endA--;
				endB--;
			}

			int numA = (endA - start), numB = (endB - start);

			// Treat excessively large differences as one single change
			if (((long)numA * numB) <= MaxComparisons)
			{
				var lengths = new int[numA + 1, numB + 1];

				for (int i = numA - 1; i >= 0; i--)
				{
					for (int j = numB - 1; j >= 0; j--)
					{
						lengths[i, j] = (same(start + i, start + j) ? 
											(lengths[i + 1, j + 1] + 1) : 
											Math.Max(lengths[i + 1, j], lengths[i, j + 1]));
					}
				}

				for (int i = 0, j = 0; (i < numA) && (j < numB); )
				{
					if (same(start + i, start + j))
						matches.Add(Tuple.Create(start + i++, start + j++));
					else if (lengths[i + 1, j] >= lengths[i, j + 1])
						i++;
					else
						j++;
				}
			}

			for (int i = 0; (endA + i) < a.Length; i++)
				matches.Add(Tuple.Create(endA + i, endB + i));

			return matches;
		}

		// --------------------------------------------------------

		// The separators stay with the preceding text
		private static string[] SplitSentences(string line)
		{
			return Regex.Split(line, @"(?<=[.!?]\s+)(?=\S)");
		}

		private static string[] SplitHtml(string html)
		{
			return Regex.Split(html, 
							   @"(?<=</(?:p|div|li|ul|ol|table|tr|h[1-6]|pre|blockquote)\s*>|<br\s*/?>|<hr[^>]*>)", 
							   RegexOptions.IgnoreCase)
						.Where(t => t.Length > 0)
						.ToArray();
		}

		private static readonly HashSet<string> VoidHtmlTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			"area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"
		};

		private static bool IsBalancedHtml(string html)
		{
			var open = new Stack<string>();

			foreach (Match tag in Regex.Matches(html, @"<(/?)([a-z][a-z0-9:]*)(?:""[^""]*""|'[^']*'|[^'"">])*>", RegexOptions.IgnoreCase))
			{
				string name = tag.Groups[2].Value.ToLowerInvariant();

				if (VoidHtmlTags.Contains(name) || tag.Value.EndsWith("/>", StringComparison.Ordinal))
					continue;

				if (tag.Groups[1].Length == 0)
					open.Push(name);
				else if ((open.Count == 0) || (open.Pop() != name))
					return false;
			}

			return (open.Count == 0);
		}
	}
}
