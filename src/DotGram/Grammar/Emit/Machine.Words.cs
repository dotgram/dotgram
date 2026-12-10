using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

/// <summary>
/// A choice of words, tried through a table of them: <c>("add"i | "alter"i | … ) &amp; ?!WordChar</c>,
/// and the same list in a namespace with a <c>wordboundary</c>, where every word carries the checks
/// of its own (§4.6).
/// </summary>
/// <remarks>
/// <para>
/// Dispatched on its first character, such a choice was a group of words for each, and every word
/// of a group a method of its own, or a block in the method that reads the choice where it was
/// alone; a list of a few hundred keywords was a method that held them all, and its first call
/// compiled them whatever word stood in the input.
/// </para>
/// <para>
/// The switch on the first character stays. A group of words is then where its words begin in a
/// string the table is written as, and one loop tries them in the order the alternatives name
/// them, each as its literal was tried: compared, refused where it stops agreeing and named as the
/// literal names itself, the input marked as run out where it ends inside the word, and the look
/// after it asked. Where the group was read with a way to come back to, the loop opens the same
/// way and moves it as the alternatives did, so that what follows the choice comes back to the
/// next word as it came back to the next alternative; and where it was read without one, it
/// opens none. What the reading answers, what it says and in what order is what the alternatives
/// answered and said: WordChoiceTests holds the one to the other.
/// </para>
/// <para>
/// Where every character of every word continues a word, a group of two words or more is first
/// walked as a tree of them: one character a step, until no word goes on with the one standing
/// there, and then the look after the word that ends there asked once. No other word can hold, so
/// a word found that way is the word the loop would have found, and what the words before it
/// would have refused is known from the words alone and written beside it; a quiet reading that
/// finds none records what the loop would have recorded without trying them. Anything else — a
/// reading that comes back to the group, a loud reading that finds no word, a look behind that
/// refuses — goes on to the loop as before.
/// </para>
/// <para>
/// A group with anything else in it — a word with a run after it, an alternative of another
/// shape, a run of texts the reader refuses together — is written as it was.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// The fewest words a choice is read through a table for: below it, the alternatives are as cheap.
	/// </summary>
	internal const int LeastWords = 4;

	/// <summary>
	/// The method that tries one word of a table (<see cref="WordReader"/>).
	/// </summary>
	string? _wordReader;

	/// <summary>
	/// The tables written so far, by what they hold, so that two choices of the same words share one.
	/// </summary>
	readonly Dictionary<string, string> _wordTables = new(StringComparer.Ordinal);

	/// <summary>
	/// A choice whose groups of words are tried through a table.
	/// </summary>
	/// <param name="Table">The constant the words are written in.</param>
	/// <param name="Groups">For each group of the dispatch, where its words begin in the table; -1 where it is written as it was.</param>
	/// <param name="Ways">Whether some group of the table is read with a way to come back to.</param>
	/// <param name="Fold">Whether the words ignore case.</param>
	/// <param name="Continues">The characters the look after a word refuses to see next.</param>
	/// <param name="Behind">The look behind every word (§4.6), and the set its refusal names; null where the words carry none.</param>
	/// <param name="Before">
	/// Whether the look stands after the choice, <c>(…) &amp; ?!WordChar</c>, rather than in every
	/// alternative: what refuses a word there refuses the choice, unless a way comes back to it.
	/// </param>
	/// <param name="Walks">Whether some group of the table is also written as a tree its reading walks (<see cref="Walked"/>).</param>
	internal sealed record WordPlan(
		string Table, int[] Groups, bool Ways, bool Fold, Node.Element Continues, (Node.Element Test, string Set)? Behind, bool Before,
		bool Walks);

	/// <summary>
	/// The method that walks the tree of a group's words (<see cref="WalkReader"/>).
	/// </summary>
	string? _walkReader;

	/// <summary>
	/// The method that says what the words before the one a walk found would have refused (<see cref="WordsBefore"/>).
	/// </summary>
	string? _wordsBefore;

	/// <summary>
	/// The word an alternative is: the literal, where it is one of the table's.
	/// </summary>
	/// <param name="look">The look after the choice, where the words are bare literals before it; null where each alternative carries its own checks.</param>
	static Node.Literal? WordOf(Node alternative, Node.Lookahead? look)
	{
		return look is not null
			? alternative as Node.Literal
			: alternative is Node.Sequence { Nodes: [Node.Behind, Node.Literal literal, Node.Lookahead { IsPositive: false }] } ? literal : null;
	}

	/// <summary>
	/// Whether a literal can be a word of a table: not empty, and ASCII, so that the case it ignores
	/// is the one the table folds.
	/// </summary>
	static bool Tabled(Node.Literal literal, bool fold)
	{
		return literal.Text.Length is > 0 and < 0xFFFF && literal.IgnoreCase == fold && literal.Text.All(static one => one <= 0x7F);
	}

	/// <summary>
	/// The element a look comes down to through calls of rules that are nothing else, where it does.
	/// </summary>
	Node.Element? ElementUnder(Node node)
	{
		var seen = new HashSet<RuleSymbol>();

		while (true)
		{
			switch (node)
			{
				case Node.Element element:
					return element;

				case Node.Call(var rule, { Count: 0 }) when seen.Add(rule) && !_graph.Types.ContainsKey(rule) && _graph.Bodies.TryGetValue(rule, out var body):
					node = body;
					break;

				default:
					return null;
			}
		}
	}

	static bool SameCharacters(Node.Element one, Node.Element other)
	{
		if (ReferenceEquals(one, other))
			return true;

		var first  = FirstSets.OfElement(one);
		var second = FirstSets.OfElement(other);

		return first.Anything == second.Anything && first.Nothing == second.Nothing && first.Ranges.SequenceEqual(second.Ranges);
	}

	/// <summary>
	/// The constant a table is written in, written once for the machine and shared by every choice
	/// whose table holds the same.
	/// </summary>
	string WordTable(string words)
	{
		if (_wordTables.TryGetValue(words, out var name))
			return name;

		name = Tag.Named("Words", _wordTables.Count);

		_extra.Add($"const string {name} = {Escaped(words)};");
		_wordTables.Add(words, name);

		return name;
	}

	/// <summary>
	/// A string literal of any characters, everything outside printable ASCII written as an escape.
	/// </summary>
	static string Escaped(string value)
	{
		var text = new StringBuilder(value.Length * 2 + 2).Append('"');

		foreach (var one in value)
		{
			if (one is '"' or '\\')
				text.Append('\\').Append(one);
			else if (one is >= ' ' and <= '~')
				text.Append(one);
			else
				text.Append("\\u").Append(((int)one).ToString("X4", CultureInfo.InvariantCulture));
		}

		return text.Append('"').ToString();
	}

	/// <summary>
	/// The method that tries the word of a table at <c>at</c> from <c>p</c>, as a literal is tried:
	/// where the input from <c>p</c> is the word, the position after it; where it is not, -1, the
	/// refusal recorded where the literal records it — at the character it stops agreeing with, where
	/// the reading moves there, or the input marked as run out where it ends inside the word.
	/// </summary>
	/// <remarks>
	/// Each word is its length, the number of the set its refusal names, and its characters, lower
	/// case where case is ignored; an upper-case ASCII letter of the input is folded before it is
	/// compared, which is the comparison an ASCII literal makes, and the length it agrees for is the
	/// one RecognizeAgreeing_DotGram walks.
	/// </remarks>
	string WordReader()
	{
		if (_wordReader is not null)
			return _wordReader;

		_wordReader = Tag.Named("RecognizeWord");

		var record = WordRefusal();
		var helper = new Writer(0);

		helper.Line(
			$"static int {_wordReader}({InputType} text, int p, string words, int word, bool fold, ref {CSharpEmitter.FailureType} failure)");

		using (helper.Block(""))
		{
			helper.Line("var length = (int)words[word];");
			helper.Line("var id     = (int)words[word + 1];");
			helper.Line("var agrees = 0;");
			helper.Line();

			using (helper.Block("while (agrees < length && (uint)(p + agrees) < (uint)text.Length)"))
			{
				helper.Line("var c = text[p + agrees];");
				helper.Line();
				helper.Line("if (fold && (uint)(c - 'A') <= 'Z' - 'A')");
				helper.Then("c = (char)(c | 0x20);");
				helper.Line();
				helper.Line("if (c != words[word + 2 + agrees])");
				helper.Then("break;");
				helper.Line();
				helper.Line("agrees++;");
			}

			helper.Line();
			helper.Line("if (agrees == length)");
			helper.Then("return p + length;");
			helper.Line();
			helper.Line("// Where it stops agreeing, as far as the last character of the word.");
			helper.Line("var at = p + (agrees < length - 1 ? agrees : length - 1);");
			helper.Line();
			helper.Line("if ((uint)at >= (uint)text.Length && p + 1 > failure.OutOfInput)");
			helper.Then("failure.OutOfInput = p + 1;");
			helper.Line();
			// The quiet reading stays where the word began, as a literal's refusal does (Sharpened, Reached).
			if (Quiets)
			{
				helper.Line("if (failure.Quiet)");
				helper.Then("at = p;");
				helper.Line();
			}

			helper.Line(record);
			helper.Line();
			helper.Line("return -1;");
		}

		_extra.Add(helper.ToString());

		return _wordReader;
	}

	/// <summary>
	/// The statement that records a word's refusal at <c>at</c> with the set numbered <c>id</c>, as a
	/// literal's refusal is recorded.
	/// </summary>
	string WordRefusal()
	{
		if (KeepsDoors)
			_expectedSets.CallsRefused = true;
		else
			_expectedSets.CallsRefuse = true;

		return KeepsDoors
			? $"{ExpectedSets.Refused}(ref failure, at, id);"
			: Quiets
			? $"if (!failure.Quiet) {ExpectedSets.Refuse}(ref failure, at, id);"
			: $"{ExpectedSets.Refuse}(ref failure, at, id);";
	}

	/// <summary>
	/// The method that walks the tree of a group's words from <c>p</c>, for as long as some word goes on
	/// with the character standing there. Where a word ends where the walk stopped, it answers where that
	/// node is, shifted left by fifteen bits, and the word's length below them; where none does, the
	/// complement of the length of the longest word the walk went past, shifted left by one, with the low
	/// bit set where the input ended while some word went on.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A node is a run of characters every word under it goes on with; the word that ends after the run
	/// (its number in the group, plus one; 0 where none does); where the refusals of the words before that
	/// one are written (0 where there are none); the number of characters that go on from there, and for
	/// each that character and the node it leads to. A character of the input is folded as
	/// <see cref="WordReader"/> folds it.
	/// </para>
	/// <para>
	/// Every character of every word continues a word (<see cref="ReaderWriter.Walked"/>), so where a word
	/// ends at a boundary, every shorter word along the walk was followed by a character that continues
	/// one, and every longer one stopped agreeing: the one word the walk can have found is the one where it
	/// stopped, and the look after it is asked once, by the reader, there. What the walk went past is what
	/// a quiet reading that finds no word records (<see cref="ReaderWriter.EmitWalk"/>).
	/// </para>
	/// </remarks>
	string WalkReader()
	{
		if (_walkReader is not null)
			return _walkReader;

		_walkReader = Tag.Named("RecognizeWalk");

		var helper = new Writer(0);

		helper.Line($"static int {_walkReader}({InputType} text, int p, string words, int node, bool fold)");

		using (helper.Block(""))
		{
			helper.Line("var from    = p;");
			helper.Line("var deepest = 0;");
			helper.Line();

			using (helper.Block("while (true)"))
			{
				// The run every word of the node goes on with: where the input leaves it, no word ends there.
				helper.Line("var stop = node + 1 + words[node];");
				helper.Line();

				using (helper.Block("for (var at = node + 1; at < stop; at++, p++)"))
				{
					helper.Line("if ((uint)p >= (uint)text.Length)");
					helper.Then("return ~(deepest << 1 | 1);");
					helper.Line();
					helper.Line("var r = text[p];");
					helper.Line();
					helper.Line("if (r != words[at] && (!fold || (uint)(r - 'A') > 'Z' - 'A' || (char)(r | 0x20) != words[at]))");
					helper.Then("return ~(deepest << 1);");
				}

				helper.Line();

				// A node nothing goes on from, which is where most words end.
				helper.Line("if (words[stop + 2] == 0)");
				helper.Then("return words[stop] != 0 ? stop << 15 | p - from : ~(deepest << 1);");
				helper.Line();

				using (helper.Block("if ((uint)p >= (uint)text.Length)"))
				{
					helper.Line("if (words[stop] != 0)");
					helper.Then("return stop << 15 | p - from;");
					helper.Line();
					helper.Line("return ~(deepest << 1 | 1);");
				}

				helper.Line();
				helper.Line("var c = text[p];");
				helper.Line();
				helper.Line("if (fold && (uint)(c - 'A') <= 'Z' - 'A')");
				helper.Then("c = (char)(c | 0x20);");
				helper.Line();
				helper.Line("var next = 0;");
				helper.Line("var last = stop + 3 + 2 * words[stop + 2];");
				helper.Line();
				helper.Line("for (var at = stop + 3; at < last; at += 2)");

				using (helper.Block(""))
				{
					using (helper.Block("if (words[at] == c)"))
					{
						helper.Line("next = words[at + 1];");
						helper.Line("break;");
					}
				}

				helper.Line();
				helper.Line("if (next == 0)");
				helper.Then("return words[stop] != 0 ? stop << 15 | p - from : ~(deepest << 1);");
				helper.Line();
				helper.Line("if (words[stop] != 0)");
				helper.Then("deepest = p - from;");
				helper.Line();
				helper.Line("node = next;");
				helper.Line("p++;");
			}
		}

		_extra.Add(helper.ToString());

		return _walkReader;
	}

	/// <summary>
	/// The method that records what the words tried before the one a walk found would have refused, from
	/// the word numbered <c>from</c> on: the refusal each recorded, in the order they were tried.
	/// </summary>
	/// <remarks>
	/// The refusals are their count, where the quiet reading's reach (<see cref="ReaderWriter.EmitWalk"/>),
	/// and whether one of them stood where the input may end; then each is three characters: the word's
	/// number in its group, where the word is written in the table, and where from <c>p</c> it refused — a word that was there whole, and the look after it
	/// refused, with 0x8000 added. Where each stood is known once the word found is: the input begins with
	/// that word, and a character that does not continue one, or ends, after it.
	/// </remarks>
	string WordsBefore()
	{
		if (_wordsBefore is not null)
			return _wordsBefore;

		_wordsBefore = Tag.Named("RecognizeWordsBefore");

		var record = WordRefusal();
		var helper = new Writer(0);

		helper.Line(
			$"static void {_wordsBefore}({InputType} text, int p, string words, int refusals, int from, ref {CSharpEmitter.FailureType} failure)");

		using (helper.Block(""))
		{
			helper.Line("var last = refusals + 3 + 3 * words[refusals];");
			helper.Line();

			using (helper.Block("for (var one = refusals + 3; one < last; one += 3)"))
			{
				helper.Line("if (words[one] < from)");
				helper.Then("continue;");
				helper.Line();
				helper.Line("var stood = (int)words[one + 2];");
				helper.Line();

				// The look after a word that was there whole, as the reader records it (ReaderWriter.Refusal).
				using (helper.Block("if (stood >= 0x8000)"))
				{
					helper.Line(
						KeepsDoors
							? "Refused_DotGram(ref failure, p + stood - 0x8000, null);"
							: Quiets
							? "if (!failure.Quiet) Refuse_DotGram(ref failure, p + stood - 0x8000, null);"
							: "Refuse_DotGram(ref failure, p + stood - 0x8000, null);");
					helper.Line("continue;");
				}

				helper.Line();
				helper.Line("var id = (int)words[words[one + 1] + 1];");
				helper.Line("var at = p + stood;");
				helper.Line();
				helper.Line("if ((uint)at >= (uint)text.Length && p + 1 > failure.OutOfInput)");
				helper.Then("failure.OutOfInput = p + 1;");
				helper.Line();

				if (Quiets)
				{
					helper.Line("if (failure.Quiet)");
					helper.Then("at = p;");
					helper.Line();
				}

				helper.Line(record);
			}
		}

		_extra.Add(helper.ToString());

		return _wordsBefore;
	}

	sealed partial class ReaderWriter
	{
		/// <summary>
		/// The look after the choice the sequence is about to write, where one follows it (EmitChoice takes it).
		/// </summary>
		Node.Lookahead? _wordLook;

		/// <summary>
		/// Which groups of a dispatched choice are tried through a table of words, and how each was
		/// read: null where none is, or the choice is not one of words.
		/// </summary>
		/// <param name="look">The look after the choice, where the sequence it stands in has one.</param>
		WordPlan? PlanWords(
			IReadOnlyList<Node> alternatives, List<(FirstSets.First Set, List<Node> Members)> groups, FollowSets.Continuation following,
			Node.Lookahead? look)
		{
			if (!machine._settings.WordTables || analyzing || !_tape || machine.BufferedInput || machine.Windowed || machine.OverKinds ||
				machine.Tracing is not null || Seamed is not null || alternatives.Count < LeastWords)
				return null;

			// The words are literals before a look that refuses what goes on after them, or each a
			// literal with the look behind and after it of its own.
			if (look is not null && alternatives.Count(static one => one is Node.Literal) < LeastWords)
				look = null;

			var first = alternatives.Select(one => WordOf(one, look)).FirstOrDefault(static one => one is not null);

			if (first is null)
				return null;

			var fold = first.IgnoreCase;

			(Node.Element Test, string Set)? behind = null;
			Node.Element? continues;

			if (look is not null)
			{
				if (!Plain(look) || machine.ElementUnder(look.Body) is not { } after)
					return null;

				continues = after;
			}
			else
			{
				continues = null;

				foreach (var alternative in alternatives)
				{
					if (alternative is not Node.Sequence { Nodes: [Node.Behind(var test) before, Node.Literal, Node.Lookahead { IsPositive: false } beyond] } ||
						!Plain(beyond) || machine.ElementUnder(beyond.Body) is not { } after)
						return null;

					var set = Expected(before, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(before)) });

					if (continues is null)
					{
						behind    = (test, set);
						continues = after;
					}
					else if (!SameCharacters(behind!.Value.Test, test) || behind.Value.Set != set || !SameCharacters(continues, after))
						return null;
				}
			}

			if (FirstSets.OfElement(continues!) is { Anything: true } or { Nothing: true })
				return null;

			var table   = new StringBuilder();
			var offsets = new int[groups.Count];
			var ways    = false;
			var tabled  = 0;
			var listed  = new List<(int Group, bool Ways, List<(int Entry, string Text)> Words)>();

			for (var g = 0; g < groups.Count; g++)
			{
				var members = groups[g].Members;
				var mode    = Mode(members, groups[g].Set, following, look, fold);

				offsets[g] = -1;

				// The word count is stored in one char; a larger group keeps the plain emission.
				if (mode is null || members.Count > 0xFFFF)
					continue;

				offsets[g] = table.Length;
				ways      |= mode.Value;
				tabled    += members.Count;

				// The count, whether the group is read with a way, and where its tree begins (0: it has none).
				table.Append((char)members.Count).Append(mode.Value ? '\u0001' : '\0').Append('\0');

				var words = new List<(int Entry, string Text)>(members.Count);

				foreach (var member in members)
				{
					var literal = WordOf(member, look)!;
					var set     = Expected(literal, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(literal)) });

					machine._expectedUsed.Add(set);

					// The table holds the number of the set in one character.
					if (!ExpectedSets.TryId(set, out var id) || id > 0xFFFF)
						return null;

					var compared = fold ? Folded(literal.Text) : literal.Text;

					words.Add((table.Length, compared));
					table.Append((char)compared.Length).Append((char)id).Append(compared);
				}

				listed.Add((offsets[g], mode.Value, words));
			}

			if (tabled < LeastWords)
				return null;

			var walks = Walked(continues!, fold, listed) && Trees(table, listed, look is not null);

			return new WordPlan(machine.WordTable(table.ToString()), offsets, ways, fold, continues!, behind, look is not null, walks);
		}

		/// <summary>
		/// Whether the words can be walked as a tree (<see cref="WalkReader"/>): every character of every
		/// word, in both cases where case is ignored, is one the look after a word refuses to see next.
		/// Then a word followed by a character of a longer one is refused by its look, and the one word a
		/// walk can find is the one where the walk stopped.
		/// </summary>
		static bool Walked(Node.Element continues, bool fold, List<(int Group, bool Ways, List<(int Entry, string Text)> Words)> listed)
		{
			var ranges = FirstSets.OfElement(continues).Ranges;

			bool Holds(char one)
			{
				foreach (var range in ranges)
					if (one >= range.From && one <= range.To)
						return true;

				return false;
			}

			foreach (var (_, _, words) in listed)
				foreach (var (_, text) in words)
				{
					// The walk answers a word's length in fifteen bits.
					if (text.Length >= 0x8000)
						return false;

					foreach (var one in text)
						if (!Holds(one) || fold && CaseFold.AsciiLetter(one) is not null && !Holds(char.ToUpperInvariant(one)))
							return false;
				}

			return true;
		}

		/// <summary>
		/// Writes after the words the tree of each group of two words or more (<see cref="WalkReader"/>), and
		/// where each tree begins into its group's third character; false, and the table as it was, where a
		/// place in it would not fit in one character, or no group has two words.
		/// </summary>
		/// <remarks>
		/// A node where a word ends names the refusals of the words tried before it (<see cref="WordsBefore"/>),
		/// worked out here from the words alone. Where the look stands after the choice and the group is read
		/// without a way, a word before it that is there whole fails the choice: such a node names no word,
		/// and the reading goes on as it always did.
		/// </remarks>
		static bool Trees(StringBuilder table, List<(int Group, bool Ways, List<(int Entry, string Text)> Words)> listed, bool before)
		{
			var written = table.Length;

			foreach (var (group, way, words) in listed)
			{
				// One word is compared as it always was: there is nothing to choose between.
				if (words.Count < 2)
					continue;

				var root = TreeNode(table, words, 0, [.. Enumerable.Range(0, words.Count)], way, before);

				if (table.Length > 0xFFFF)
					break;

				table[group + 2] = (char)root;
			}

			if (table.Length <= 0xFFFF)
				return table.Length > written;

			table.Length = written;

			foreach (var (group, _, _) in listed)
				table[group + 2] = '\0';

			return false;
		}

		/// <summary>
		/// Writes the node of the words of a group that agree on their first <paramref name="depth"/>
		/// characters, its children first, and answers where it begins.
		/// </summary>
		static int TreeNode(StringBuilder table, List<(int Entry, string Text)> words, int depth, List<int> members, bool way, bool before)
		{
			// The characters every word of the node goes on with, where none ends before them: compared in a
			// run, with nothing to choose between.
			var run = depth;

			while (members.All(i => words[i].Text.Length > run && words[i].Text[run] == words[members[0]].Text[run]))
				run++;

			// The word that ends after the run, the first that does; and what goes on from there, by
			// character, in the order the characters are first met.
			var ends     = -1;
			var children = new List<(char One, List<int> Members)>();

			foreach (var i in members)
			{
				var text = words[i].Text;

				if (text.Length == run)
				{
					if (ends < 0)
						ends = i;

					continue;
				}

				var one   = text[run];
				var child = children.FindIndex(pair => pair.One == one);

				if (child < 0)
					children.Add((one, [i]));
				else
					children[child].Members.Add(i);
			}

			var written  = children.Select(child => (child.One, At: TreeNode(table, words, run + 1, child.Members, way, before))).ToList();
			var refusals = 0;

			if (ends > 0)
			{
				if (Refusals(words, ends, way, before) is { } said)
				{
					// What a quiet reading records of them: where the furthest of their looks refused (the
					// words themselves refuse where they began), and whether one stood where the word found
					// ends, which is where the input may end.
					var reach   = said.Where(static one => one.Stood >= 0x8000).Select(static one => one.Stood - 0x8000).DefaultIfEmpty(0).Max();
					var length  = words[ends].Text.Length;
					var runsOut = said.Exists(one => one.Stood == length);

					refusals = table.Length;
					table.Append((char)said.Count).Append((char)reach).Append(runsOut ? '\u0001' : '\0');

					foreach (var (word, entry, stood) in said)
						table.Append((char)word).Append((char)entry).Append((char)stood);
				}
				else
				{
					ends = -1;
				}
			}

			var node = table.Length;

			table.Append((char)(run - depth)).Append(words[members[0]].Text, depth, run - depth);
			table.Append(ends < 0 ? '\0' : (char)(ends + 1)).Append((char)refusals).Append((char)written.Count);

			foreach (var (one, at) in written)
				table.Append(one).Append((char)at);

			return node;
		}

		/// <summary>
		/// What each word tried before <paramref name="found"/> refused where the input is that word and then
		/// a character that does not continue one, or the end: the word's number, where it is written, and
		/// where it refused from where the words begin (with 0x8000 added where it was there whole and the look
		/// after it refused) — as <see cref="WordReader"/> and the look after a word work it out. False where
		/// such a word fails the choice (<see cref="Trees"/>): null.
		/// </summary>
		static List<(int Word, int Entry, int Stood)>? Refusals(List<(int Entry, string Text)> words, int found, bool way, bool before)
		{
			var said = new List<(int Word, int Entry, int Stood)>(found);
			var text = words[found].Text;

			for (var i = 0; i < found; i++)
			{
				var entry  = words[i].Entry;
				var other  = words[i].Text;
				var agrees = 0;

				while (agrees < other.Length && agrees < text.Length && other[agrees] == text[agrees])
					agrees++;

				if (agrees == other.Length)
				{
					if (before && !way)
						return null;

					said.Add((i, entry, 0x8000 + agrees));
				}
				else
					said.Add((i, entry, agrees < other.Length - 1 ? agrees : other.Length - 1));
			}

			return said;
		}

		/// <summary>
		/// Whether a negative look refuses as any look does where it holds: one bit, a refusal that
		/// names nothing where it stands, and nothing said of the end of the input.
		/// </summary>
		bool Plain(Node.Lookahead look)
		{
			return !machine._quietLooks.Contains(look) && !Machine.IsAny(look.Body, machine._graph.Segmented) && !machine.IsSegmentAny(look.Body);
		}

		/// <summary>
		/// How a group was read, where the table can try its words as it was: true with a way to come
		/// back to, false without (one word, or words of which no two can both hold); null where it
		/// holds anything but words, or was read some other way.
		/// </summary>
		/// <remarks>
		/// The questions EmitAmong asks of a group the switch chose, asked the same way.
		/// </remarks>
		bool? Mode(List<Node> members, FirstSets.First set, FollowSets.Continuation following, Node.Lookahead? look, bool fold)
		{
			foreach (var member in members)
				if (WordOf(member, look) is not { } literal || !Tabled(literal, fold) || machine.IsPending(member))
					return null;

			if (members.Count == 1)
				return false;

			var dispatched = _dispatched;

			_dispatched = set;

			var door = Doorway(members) is { } gate && !Chosen(gate);

			_dispatched = dispatched;

			if (door || Closing(members, following) is not null)
				return null;

			return WritesAWay(members, following);
		}

		/// <summary>
		/// The words of the group the switch chose, tried one after another from the table, after the
		/// switch has put where they begin in <paramref name="chosen"/>; nothing where it chose a group
		/// written as it was.
		/// </summary>
		void EmitWords(Writer code, WordPlan words, string chosen)
		{
			var reader = machine.WordReader();
			var number = (_calls++).ToString(CultureInfo.InvariantCulture);
			var count  = "wn" + number;
			var way    = "wy" + number;
			var at     = "wk" + number;
			var word   = "wo" + number;
			var read   = "wr" + number;
			var found  = "wf" + number;
			var skip   = "wj" + number;
			var stops  = "wb" + number;
			var fold   = words.Fold ? "true" : "false";

			using (words.Groups.Contains(-1) ? code.Block($"if ({chosen} >= 0)") : null)
			{
				code.Line($"var {count} = (int){words.Table}[{chosen}];");
				code.Line($"var {at} = 0;");

				// Read with a way, the group opens it where it is first read and, where the reading is
				// a replay, takes the word the way stands at, as the alternatives took theirs.
				if (words.Ways)
				{
					code.Line($"var {way} = -1;");
					code.Line();

					using (code.Block($"if ({words.Table}[{chosen} + 1] != 0)"))
					{
						using (code.Block("if (ways.Cursor < ways.Count)"))
						{
							code.Line($"{way} = ways.Cursor;");
							code.Line($"{at} = ways.Items[{way} * 2];");
							code.Line("ways.Cursor++;");
						}

						code.Line("else");
						code.Then($"{way} = ways.Open(0, {count} - 1);");
					}
				}

				code.Line();
				code.Line($"var {found} = -1;");
				code.Line();

				// The words walked as a tree, where the group has one: the word the walk stopped at, where the
				// look after it holds there, is the word the loop below would have found, and what the words
				// before it would have refused is recorded as they would have recorded it.
				if (words.Walks)
					EmitWalk(code, words, chosen, number);

				using (words.Walks ? code.Block($"if ({found} < 0)") : null)
				{
					code.Line($"var {word} = {chosen} + 3;");
					code.Line();
					code.Line($"for (var {skip} = 0; {skip} < {at}; {skip}++)");
					code.Then($"{word} += {words.Table}[{word}] + 2;");
					code.Line();

					using (code.Block($"for (; {at} < {count}; {at}++, {word} += {words.Table}[{word}] + 2)"))
					{
						// Each word as its alternative read it: the look behind, the literal, the look after.
						if (words.Behind is { } behind)
						{
							machine._expectedUsed.Add(behind.Set);

							code.Line($"var {read} = -1;");
							code.Line($"var {stops} = false;");
							code.Line();

							using (code.Block("if (p > 0)"))
							{
								code.Line($"c = {machine.ReadAt("p - 1")};");
								code.Line($"{stops} = {CSharpEmitter.Test(behind.Test, machine.Tabulate)};");
							}

							code.Line();

							using (code.Block($"if ({stops})"))
								code.Line(Refusal(behind.Set));

							code.Line("else");
						}

						using (words.Behind is null ? null : code.Block(""))
						{
							code.Line($"{(words.Behind is null ? "var " : "")}{read} = {reader}(text, p, {words.Table}, {word}, {fold}, ref failure);");
							code.Line();

							using (code.Block($"if ({read} >= 0 && {machine.RawWithin(read)})"))
							{
								code.Line($"c = {machine.ReadAt(read)};");
								code.Line();

								using (code.Block($"if ({CSharpEmitter.Test(words.Continues, machine.Tabulate)})"))
								{
									code.Line(Refusal("null", at: read));

									// A look after the choice refuses the choice, but where a way comes back
									// to the next word.
									if (!words.Before)
										code.Line($"{read} = -1;");
									else if (words.Ways)
									{
										code.Line($"if ({way} < 0)");
										code.Then(Fails());
										code.Line();
										code.Line($"{read} = -1;");
									}
									else
										code.Line(Fails());
								}
							}
						}

						code.Line();

						using (code.Block($"if ({read} >= 0)"))
						{
							code.Line($"{found} = {read};");
							code.Line("break;");
						}

						if (words.Ways)
						{
							code.Line();
							code.Line($"if ({way} >= 0 && {at} < {count} - 1)");
							code.Then($"ways.Next({way}, {at} + 1, {count} - 1);");
						}
					}
				}

				code.Line();
				code.Line($"if ({found} < 0)");
				code.Then(Fails());
				code.Line();
				code.Line($"p = {found};");
			}
		}

		/// <summary>
		/// The walk of a group's tree (<see cref="WalkReader"/>), from where the words begin. Where it stops at
		/// a word whose look after it holds there, and which is not one the loop would no longer try, that
		/// word is the one found, the words before it say what they would have refused, and a way the group
		/// opened stands where the loop would have left it. Where it finds none, a quiet reading that tries
		/// the group from its first word records what the loop would have recorded and fails as it would
		/// have; any other reading goes on to the loop.
		/// </summary>
		/// <remarks>
		/// A quiet reading that keeps its doors records nothing of a refusal but where it stood
		/// (Refused_DotGram): each word at <c>p</c>, where the quiet reading refuses a literal, and the look
		/// after a word that was there whole where the word ended. So what the loop leaves is the furthest
		/// of those, the input marked as run out where it ended while a word went on, and the way at the last
		/// word. Only where the look after a word refuses the word alone: where it refuses the choice, the
		/// loop stops at the first word that was there whole.
		/// </remarks>
		void EmitWalk(Writer code, WordPlan words, string chosen, string number)
		{
			var walker = machine.WalkReader();
			var before = machine.WordsBefore();
			var count  = "wn" + number;
			var way    = "wy" + number;
			var at     = "wk" + number;
			var found  = "wf" + number;
			var walks  = "wa" + number;
			var walked = "wz" + number;
			var ended  = "we" + number;
			var node   = "wt" + number;
			var holds  = "wh" + number;
			var said   = "ws" + number;
			var quiet  = "wq" + number;
			var fold   = words.Fold ? "true" : "false";
			var quiets = machine.KeepsDoors && machine.Quiets;
			var fails  = quiets && !words.Before;

			code.Line($"var {walks} = {words.Table}[{chosen} + 2] != 0;");

			if (fails)
				code.Line($"var {quiet} = -1;");

			// The look behind is the same for every word: where it refuses, the loop says so for each.
			if (words.Behind is { } behind)
			{
				code.Line();

				using (code.Block($"if ({walks} && p > 0)"))
				{
					code.Line($"c = {machine.ReadAt("p - 1")};");
					code.Line($"{walks} = !({CSharpEmitter.Test(behind.Test, machine.Tabulate)});");
				}
			}

			code.Line();

			using (code.Block($"if ({walks})"))
			{
				code.Line($"var {walked} = {walker}(text, p, {words.Table}, {words.Table}[{chosen} + 2], {fold});");
				code.Line();

				using (code.Block($"if ({walked} > 0)"))
				{
					code.Line($"var {node} = {walked} >> 15;");
					code.Line($"var {ended} = p + ({walked} & 0x7FFF);");
					code.Line();

					// A word the loop has gone past, where it came back to the group, is not one it finds again.
					using (words.Ways ? code.Block($"if ({words.Table}[{node}] - 1 >= {at})") : null)
					{
						code.Line($"var {holds} = true;");
						code.Line();

						using (code.Block($"if ({machine.RawWithin(ended)})"))
						{
							code.Line($"c = {machine.ReadAt(ended)};");
							code.Line($"{holds} = !({CSharpEmitter.Test(words.Continues, machine.Tabulate)});");
						}

						code.Line();

						using (code.Block($"if ({holds})"))
						{
							code.Line($"var {said} = (int){words.Table}[{node} + 1];");
							code.Line();

							using (code.Block($"if ({said} != 0)"))
							{
								// A quiet reading from the first word: the furthest the looks of the words
								// before refused, and the end of the input where one of them stood there.
								if (quiets)
								{
									using (code.Block($"if (failure.Quiet && {at} == 0)"))
									{
										code.Line($"if (failure.Looking == 0 && p + {words.Table}[{said} + 1] > failure.Position)");
										code.Then($"failure.Position = p + {words.Table}[{said} + 1];");
										code.Line();
										code.Line($"if ({words.Table}[{said} + 2] != 0 && {machine.RawPast(ended)} && p + 1 > failure.OutOfInput)");
										code.Then("failure.OutOfInput = p + 1;");
									}

									code.Line("else");
								}

								code.Then($"{before}(text, p, {words.Table}, {said}, {at}, ref failure);");
							}

							code.Line();

							if (words.Ways)
							{
								code.Line($"if ({way} >= 0 && {words.Table}[{node}] - 1 > {at})");
								code.Then($"ways.Next({way}, {words.Table}[{node}] - 1, {count} - 1);");
								code.Line();
							}

							code.Line($"{found} = {ended};");
						}

						if (fails)
						{
							code.Line("else");
							code.Then($"{quiet} = ({walked} & 0x7FFF) << 1;");
						}
					}
				}

				if (fails)
				{
					code.Line("else");
					code.Then($"{quiet} = ~{walked};");
				}
			}

			code.Line();

			if (!fails)
				return;

			// Found no word: a quiet reading from the first word fails as the loop would have.
			using (code.Block($"if ({quiet} >= 0 && {at} == 0 && failure.Quiet)"))
			{
				code.Line($"if (failure.Looking == 0 && p + ({quiet} >> 1) > failure.Position)");
				code.Then($"failure.Position = p + ({quiet} >> 1);");
				code.Line();
				code.Line($"if (({quiet} & 1) != 0 && p + 1 > failure.OutOfInput)");
				code.Then("failure.OutOfInput = p + 1;");
				code.Line();

				if (words.Ways)
				{
					code.Line($"if ({way} >= 0 && {count} > 1)");
					code.Then($"ways.Next({way}, {count} - 1, {count} - 1);");
					code.Line();
				}

				code.Line(Fails());
			}

			code.Line();
		}
	}

	/// <summary>
	/// A word as the table compares it where case is ignored: ASCII letters in lower case.
	/// </summary>
	static string Folded(string text)
	{
		var folded = new StringBuilder(text.Length);

		foreach (var one in text)
			folded.Append(CaseFold.AsciiLetter(one) ?? one);

		return folded.ToString();
	}
}
