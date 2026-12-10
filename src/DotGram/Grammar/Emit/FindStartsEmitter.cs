using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	/// <summary>
	/// What a <c>find</c> searches for before it tries a position (<see cref="FindStarts"/>), or null
	/// where it tries every one.
	/// </summary>
	/// <remarks>
	/// Not in a trace build, whose sink is told of every reading a <c>find</c> makes and is told of
	/// the same readings it always was; and not for a set the search would stop at everywhere.
	/// </remarks>
	static FindStarts.Start? StartsOf(
		RecognitionGraph graph, Publication publication, GramCompilerOptions options, TraceTables? tracing)
	{
		if (publication.Kind != PublishKind.Find || tracing is not null || !options.FindStarts)
			return null;

		return FindStarts.Of(graph, publication.Rule) is { } start && StartsSearch(start.Ranges) is not null ? start : null;
	}

	/// <summary>
	/// Whether a <c>find</c> over a string answers with the text it matched, which its match then cuts where
	/// <c>Value</c> is asked for (<see cref="MatchCut"/>) rather than as the occurrence is found.
	/// </summary>
	static bool CutsText(Publication publication, string? built, string value)
	{
		return publication.Kind == PublishKind.Find && built is null && value == "string";
	}

	/// <summary>Whether any <c>find</c> of the grammar does (<see cref="CutsText(Publication, string?, string)"/>).</summary>
	static bool CutsText(RecognitionGraph graph, ResultTypes results)
	{
		foreach (var publication in graph.Publications)
		{
			var value = publication.ResultType is { } contract
				? contract.Element + (contract.IsSequence ? "[]" : "")
				: results.QualifiedOf(publication.Rule) ?? "string";

			if (CutsText(publication, results.QualifiedOf(publication.Rule), value))
				return true;
		}

		return false;
	}

	/// <summary>The method a <c>find</c> of the rule asks where an occurrence can begin.</summary>
	static string StartsMethodOf(RuleSymbol rule)
	{
		return Named("Starts", IdentifierOf(rule));
	}

	/// <summary>
	/// How a set of items is searched for: a search every target has, or one of .NET 8 with what
	/// stands in for it elsewhere.
	/// </summary>
	/// <param name="Portable">The search over <c>text.Slice(at)</c> where every target has it, or null.</param>
	/// <param name="Modern">
	/// The search .NET 8 and later have, where there is no portable one; where it asks a <c>SearchValues</c>,
	/// the method alone, handed the text and the values where it is written.
	/// </param>
	/// <param name="Values">The items of the <c>SearchValues</c> the modern search asks, where it asks one.</param>
	/// <param name="Low">Which of the items below 64 may begin an occurrence, a bit each, for the loop elsewhere.</param>
	/// <param name="High">Which of the items from 64 to 127 may.</param>
	/// <param name="Beyond">Whether any item from 128 up may: the loop elsewhere stops at every one of them then.</param>
	sealed record Search(string? Portable, string? Modern, string? Values, ulong Low, ulong High, bool Beyond)
	{
		/// <summary>
		/// Whether the item <c>c</c> may begin an occurrence: exactly, where the items are few, and by the two
		/// words of bits otherwise, every item from 128 up taken where any of them may.
		/// </summary>
		public string Test(IReadOnlyList<CharRange> ranges)
		{
			if (Portable is not null)
				return string.Join(" || ", ranges.SelectMany(static range => Enumerable.Range(range.From, range.To - range.From + 1))
					.Select(static item => $"c == {Char((char)item)}"));

			var low  = $"0x{Low.ToString("X16", CultureInfo.InvariantCulture)}UL";
			var high = $"0x{High.ToString("X16", CultureInfo.InvariantCulture)}UL";
			var bits = $"(c < 64 ? {low} >> c : {high} >> (c - 64)) & 1";

			return Beyond ? $"c >= 128 || ({bits}) != 0" : $"c < 128 && ({bits}) != 0";
		}
	}

	/// <summary>How many items a search names one by one: as many as <c>IndexOfAny</c> vectorizes.</summary>
	const int FewItems = 5;

	/// <summary>
	/// How the items of <paramref name="ranges"/> are searched for, or null where the search would stop at
	/// every item there is.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A few items are named one by one, which every target can search for and the runtime vectorizes.
	/// Past that, .NET 8 searches for a range, for everything but a few items or a range, or for a set it
	/// builds once (<c>SearchValues</c>); elsewhere a loop tests each item against two words of bits.
	/// </para>
	/// <para>
	/// A set is what <c>SearchValues</c> is given only where it is small enough to write down: its items
	/// below 128. Where the set holds any above them, every item above them is a place to stop: more
	/// stops than the set has, and never fewer.
	/// </para>
	/// </remarks>
	static Search? StartsSearch(IReadOnlyList<CharRange> ranges)
	{
		var count = 0L;

		foreach (var range in ranges)
			count += range.To - range.From + 1;

		var low    = 0UL;
		var high   = 0UL;
		var beyond = false;

		foreach (var range in ranges)
			for (var c = (int)range.From; c <= range.To; c++)
			{
				if (c >= 128)
				{
					beyond = true;

					break;
				}

				if (c < 64)
					low |= 1UL << c;
				else
					high |= 1UL << (c - 64);
			}

		if (beyond && low == ulong.MaxValue && high == ulong.MaxValue)
			return null;

		if (count <= FewItems)
			return new Search(Few("IndexOf", "IndexOfAny", ranges), null, null, low, high, beyond);

		var outside = FirstSets.Complement(ranges);
		var missing = 0L;

		foreach (var range in outside)
			missing += range.To - range.From + 1;

		string? modern =
			ranges is [var only]   ? $"global::System.MemoryExtensions.IndexOfAnyInRange(text.Slice(at), {Char(only.From)}, {Char(only.To)})" :
			missing <= FewItems    ? Few("IndexOfAnyExcept", "IndexOfAnyExcept", outside) :
			outside is [var other] ? $"global::System.MemoryExtensions.IndexOfAnyExceptInRange(text.Slice(at), {Char(other.From)}, {Char(other.To)})" :
			null;

		if (modern is not null)
			return new Search(null, modern, null, low, high, beyond);

		// The items below 128 that may begin an occurrence, or, where every item above them may too, the
		// ones that may not.
		var values = new StringBuilder();

		for (var c = 0; c < 128; c++)
		{
			var holds = c < 64 ? (low >> c & 1) != 0 : (high >> (c - 64) & 1) != 0;

			if (holds != beyond)
				values.Append((char)c);
		}

		var search = beyond ? "IndexOfAnyExcept" : "IndexOfAny";

		return new Search(null, $"global::System.MemoryExtensions.{search}", values.ToString(), low, high, beyond);

		static string Few(string one, string several, IReadOnlyList<CharRange> ranges)
		{
			var items = new List<char>();

			foreach (var range in ranges)
				for (var c = (int)range.From; c <= range.To; c++)
					items.Add((char)c);

			var span = "text.Slice(at)";

			return items.Count switch
			{
				1    => $"global::System.MemoryExtensions.{one}({span}, {Char(items[0])})",
				<= 3 => $"global::System.MemoryExtensions.{several}({span}, {string.Join(", ", items.Select(Char))})",
				_    => $"global::System.MemoryExtensions.{several}({span}, global::System.MemoryExtensions.AsSpan({Quoted(new string(items.ToArray()))}))",
			};
		}
	}

	/// <summary>
	/// The search a <c>find</c> of <paramref name="rule"/> makes for where an occurrence can begin: a
	/// method asked at a position, answering the first position at or past it where one can, or -1.
	/// </summary>
	/// <remarks>
	/// One a rule, whichever of its publications and forms ask it. A text a reader holds in a window
	/// is searched by it as a string is: an item is the place an occurrence can begin, whether or not
	/// what follows it has been read yet.
	/// </remarks>
	static void EmitStartsMethod(Writer file, RuleSymbol rule, string name, FindStarts.Start start)
	{
		var search = StartsSearch(start.Ranges)!;
		var method = StartsMethodOf(rule);
		var values = Named("Starting", IdentifierOf(rule));

		if (search.Values is not null)
		{
			file.Line("#if NET8_0_OR_GREATER");
			file.Line($"/// <summary>The items <see cref=\"{method}\"/> searches for.</summary>");
			file.Line(
				$"static readonly global::System.Buffers.SearchValues<char> {values} = " +
				$"global::System.Buffers.SearchValues.Create({Quoted(search.Values).Replace("\u007f", "\\u007f")});");
			file.Line("#endif");
			file.Line();
		}

		file.Line($"/// <summary>Where an occurrence of <c>{name}</c> can begin, at <paramref name=\"at\"/> or past it; -1 where none can.</summary>");

		var test = search.Test(start.Ranges);

		using (file.Block($"static int {method}(global::System.ReadOnlySpan<char> text, int at)"))
		{
			// The item where the search begins first: where occurrences stand one after another, the next
			// begins where the last ended, and a search would be asked to find what is already in hand.
			void Here()
			{
				using (file.Block("if (at < text.Length)"))
				{
					file.Line("var c = text[at];");
					file.Line();
					file.Line($"if ({test})");
					file.Then("return at;");
				}

				file.Line();
			}

			if (search.Portable is not null)
			{
				Here();
				file.Line($"var found = {search.Portable};");
				file.Line();
				file.Line("return found < 0 ? -1 : at + found;");

				return;
			}

			file.Line("#if NET8_0_OR_GREATER");
			Here();
			file.Line(search.Values is null ? $"var found = {search.Modern};" : $"var found = {search.Modern}(text.Slice(at), {values});");
			file.Line();
			file.Line("return found < 0 ? -1 : at + found;");
			file.Line("#else");

			using (file.Block("for (; at < text.Length; at++)"))
			{
				file.Line("var c = text[at];");
				file.Line();
				file.Line($"if ({test})");
				file.Then("return at;");
			}

			file.Line();
			file.Line("return -1;");
			file.Line("#endif");
		}
	}
}
