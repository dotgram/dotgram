using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The endings a lexical engine remembers for the calls of its recursive rules within one reading
/// (<c>Machine.CallEnds.cs</c>), over small split grammars whose token reads a nest: that a nest read once per
/// alternative at every level costs its depth with them and twice the depth without, that the engine answers
/// what the engine without them answers wherever the reading begins again with them, and that a grammar
/// without the shape is written as it was.
/// </summary>
/// <remarks>
/// The store is engaged by a count of the calls a reading takes back (<c>After</c>), which a build with
/// <c>DOTGRAM_COUNTS</c> lets a test set: the answers are held alike with the store from the first call taken
/// back, from a few, from the default, and never.
/// </remarks>
public sealed class CallEndsTests
{
	/// <summary>
	/// The textbook shape inside a token: two alternatives that read a bracketed nest of the rule itself and
	/// are told apart only by the sign after the bracket, so that <c>#((a)-)-</c> reads the inner bracket once
	/// as <c>B</c>, which fails at the sign, and again as <c>C</c>, at every level.
	/// </summary>
	const string Textbook =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tNest : @string = \"#\" & a: A => @(a)\n" +
		"\tA : @string = b: B => @(b) | c: C => @(c) | n: Name => @(n)\n" +
		"\tB : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"\tC : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
		"\tName : @string = ['a'..'z']+\n" +
		"}\n" +
		"Start : @string = n: Lexical.Nest & eof => @(n)\n" +
		"parse Start\n";

	/// <summary>
	/// The same with what cuts a reading short and what reads ahead: a bracket closed inside an atomic group,
	/// which puts out the ways back of the calls inside it, a look that reads the nest before it is read, and a
	/// sign refused by a look after it.
	/// </summary>
	const string Committed =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tNest : @string = \"#\" & a: A => @(a)\n" +
		"\tA : @string = b: B => @(b) | c: C => @(c) | d: D => @(d) | e: E => @(e) | n: Name => @(n)\n" +
		"\tB : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"\tC : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
		"\tD : @string = '[' & { a: A & ']' } & ?!'!' & '*' => @(\"*\" + a)\n" +
		"\tE : @string = ?=('<' & A & '>') & '<' & a: A & '>' => @(\"<\" + a)\n" +
		"\tName : @string = ['a'..'z']+\n" +
		"}\n" +
		"Start : @string = n: Lexical.Nest & eof => @(n)\n" +
		"parse Start\n";

	/// <summary>
	/// A guard over the value of the nest inside: <c>C</c> takes only a nest <c>B</c> or a name built, and reads the
	/// value to say so, while the text is read. A call answered from the endings has built no value yet.
	/// </summary>
	const string GuardReading =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tNest : @string = \"#\" & a: A => @(a)\n" +
		"\tA : @string = b: B => @(b) | c: C => @(c) | n: Name => @(n)\n" +
		"\tB : @string = '(' & a: A & ')' & '+' => @(\"B\" + a)\n" +
		"\tC : @string = '(' & a: A & when @(!a.StartsWith(\"C\")) & ')' & ('+' | '-') => @(\"C\" + a)\n" +
		"\tName : @string = ['a'..'z']+\n" +
		"}\n" +
		"Start : @string = n: Lexical.Nest & eof => @(n)\n" +
		"parse Start\n";

	/// <summary>The same guard comparing the value, which reads nothing of it: a value missing is refused, not thrown at.</summary>
	const string GuardComparing =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tNest : @string = \"#\" & a: A => @(a)\n" +
		"\tA : @string = b: B => @(b) | c: C => @(c) | n: Name => @(n)\n" +
		"\tB : @string = '(' & a: A & ')' & '+' => @(\"B\" + a)\n" +
		"\tC : @string = '(' & a: A & when @(a != \"a\") & ')' & ('+' | '-') => @(\"C\" + a)\n" +
		"\tName : @string = ['a'..'z']+\n" +
		"}\n" +
		"Start : @string = n: Lexical.Nest & eof => @(n)\n" +
		"parse Start\n";

	/// <summary>A guard in the rule that reaches itself, over the value of its own call inside.</summary>
	const string GuardInside =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tNest : @string = \"#\" & r: R => @(r)\n" +
		"\tR : @string = '(' & r: R & ')' & when @(r.Length < 3) & '+' => @(\"p\" + r) | '(' & r: R & ')' & '-' => @(\"q\" + r) | 'a' => @(\"a\")\n" +
		"}\n" +
		"Start : @string = n: Lexical.Nest & eof => @(n)\n" +
		"parse Start\n";

	/// <summary>
	/// The textbook shape with a guard in the rule that reaches itself over text alone, before the call: it reads no
	/// value, and the endings are remembered.
	/// </summary>
	const string GuardOverText =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tNest : @string = \"#\" & a: A => @(a)\n" +
		"\tA : @string = b: B => @(b) | c: C => @(c) | n: Name => @(n)\n" +
		"\tB : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"\tC : @string = o: '(' & when @(o.Length == 1) & a: A & ')' & '-' => @(\"-\" + a)\n" +
		"\tName : @string = ['a'..'z']+\n" +
		"}\n" +
		"Start : @string = n: Lexical.Nest & eof => @(n)\n" +
		"parse Start\n";

	static string Grammar(string name)
	{
		return name switch
		{
			nameof(Textbook)       => Textbook,
			nameof(Committed)      => Committed,
			nameof(GuardReading)   => GuardReading,
			nameof(GuardComparing) => GuardComparing,
			nameof(GuardInside)    => GuardInside,
			nameof(GuardOverText)  => GuardOverText,
			_                      => throw new ArgumentOutOfRangeException(nameof(name), name, null),
		};
	}

	static string Nest(int depth, string sign)
	{
		return "#" + string.Concat(Enumerable.Repeat("(", depth)) + "a" + string.Concat(Enumerable.Repeat(")" + sign, depth));
	}

	[Fact]
	public void A_nest_read_once_per_alternative_costs_its_depth()
	{
		var with = Compiled(Textbook, remembers: true, counts: true);

		// From the default count on: the first levels are read as they always were, and the reading begins
		// again remembering once it has gone back that often.
		long[] remembered = [.. new[] { 16, 32, 64, 128 }.Select(n => Steps(with, Nest(n, "-"), after: null))];

		Assert.True(
			remembered[3] <= 2.5 * remembered[2] && remembered[2] <= 2.5 * remembered[1],
			$"Remembered: {string.Join(", ", remembered)} steps at 16, 32, 64 and 128 levels.");

		// And remembering from the first call taken back, where small nests show it.
		long[] early = [.. new[] { 4, 8, 16, 32 }.Select(n => Steps(with, Nest(n, "-"), after: 0))];

		Assert.True(
			early[3] <= 2.5 * early[2] && early[2] <= 2.5 * early[1] && early[1] <= 2.5 * early[0],
			$"Remembered from the first: {string.Join(", ", early)} steps at 4, 8, 16 and 32 levels.");

		// Without them, four levels more cost far more than twice as much: the doubling they take away.
		var without = Compiled(Textbook, remembers: false, counts: true);

		long[] forgotten = [.. new[] { 4, 8, 12 }.Select(n => Steps(without, Nest(n, "-"), after: null))];

		Assert.True(
			forgotten[1] > 8 * forgotten[0] && forgotten[2] > 8 * forgotten[1],
			$"Forgotten: {string.Join(", ", forgotten)} steps at 4, 8 and 12 levels.");
	}

	[Theory]
	[InlineData("#((a)-)-", "--a")]
	[InlineData("#(((a)+)-)-", "--+a")]
	[InlineData("#((((a)-)-)-)-", "----a")]
	[InlineData("#((a)+)+", "++a")]
	public void A_call_answered_from_its_endings_is_handed_the_value_read_again(string input, string value)
	{
		foreach (var after in Afters)
		{
			var match = Matched(Compiled(Textbook, remembers: true, counts: true), input, after);

			Assert.True(match.IsSuccess, match.Error);
			Assert.Equal(value, match.Value);
		}
	}

	/// <summary>
	/// Every text over the nest's alphabet up to a length, and longer ones at random, read with the endings
	/// remembered from every count and without them: the same success, value, refusal and place, the
	/// engine's own checks on (<c>DOTGRAM_CHECKS</c>), which hold the store to the arena at every return.
	/// </summary>
	[Theory]
	[InlineData(nameof(Textbook), "()+-a", 6)]
	[InlineData(nameof(Committed), "()[]<>+-*!a", 4)]
	[InlineData(nameof(GuardReading), "()+-a", 6)]
	[InlineData(nameof(GuardComparing), "()+-a", 6)]
	[InlineData(nameof(GuardInside), "()+-a", 6)]
	[InlineData(nameof(GuardOverText), "()+-a", 6)]
	public void The_endings_answer_what_the_engine_without_them_answers(string grammar, string alphabet, int every)
	{
		var text     = Grammar(grammar);
		var with     = Compiled(text, remembers: true, counts: true, checks: true);
		var without  = Compiled(text, remembers: false);
		var random   = new Random(20261223);
		var failures = new List<string>();
		var texts    = new List<string>();

		foreach (var length in Enumerable.Range(0, every + 1))
			texts.AddRange(Every(alphabet, length).Select(static one => "#" + one));

		for (var i = 0; i < 2000; i++)
			texts.Add("#" + new string([.. Enumerable.Range(0, random.Next(6, 24)).Select(_ => alphabet[random.Next(alphabet.Length)])]));

		texts.Add(Nest(12, "-"));
		texts.Add(Nest(12, "-")[..^1]);
		texts.Add(Nest(12, "+") + ")");

		foreach (var input in texts)
		{
			var expected = Read(without, input, after: null);

			foreach (var after in Afters)
			{
				var got = Answered(with, input, after);

				if (got != expected)
					failures.Add($"{input} after {after?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "default"}: {got} against {expected}");
			}
		}

		Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
	}

	/// <summary>
	/// A guard that reads a value reads it while the text is read, before a call answered from the endings is read
	/// again for its value: the engine of such a grammar remembers nothing, and a parser built as a release is (no
	/// <c>DOTGRAM_COUNTS</c>) answers deep nests, past the default count, as it answers without the request. One whose
	/// guard reads only text remembers them.
	/// </summary>
	[Theory]
	[InlineData(nameof(GuardReading))]
	[InlineData(nameof(GuardComparing))]
	[InlineData(nameof(GuardInside))]
	public void A_guard_that_reads_a_value_is_answered_without_the_endings(string grammar)
	{
		var text     = Grammar(grammar);
		var with     = Compiled(text, remembers: true);
		var without  = Compiled(text, remembers: false);
		var failures = new List<string>();

		foreach (var depth in new[] { 4, 8, 12, 13, 14 })
			foreach (var sign in new[] { "+", "-" })
				foreach (var inner in new[] { "a", "(a)+", "(a)-" })
				{
					var input = "#" + string.Concat(Enumerable.Repeat("(", depth)) + inner + string.Concat(Enumerable.Repeat(")" + sign, depth));

					foreach (var one in new[] { input, input[..^1], input + ")" })
					{
						var expected = Read(without, one, after: null);
						var got      = Answered(with, one, after: null);

						if (got != expected)
							failures.Add($"{one}: {got} against {expected}");
					}
				}

		Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
		Assert.DoesNotContain("CallEnds", Source(text, remembers: true), StringComparison.Ordinal);
		Assert.Contains("CallEnds", Source(GuardOverText, remembers: true), StringComparison.Ordinal);
	}

	/// <summary>
	/// The store's open tables put a key first at a slot of the product's high half: over a table of 2^25 slots, the
	/// keys of the places and the endings of a long text land in its upper half as often as in its lower. With fewer
	/// bits the upper half of a table past 2^24 slots was no key's first, and every key went on through the runs below
	/// it, a reading of 64 KB that filled one taking an hour.
	/// </summary>
	[Fact]
	public void The_store_spreads_its_keys_over_every_slot_of_a_large_table()
	{
		var store = Compiled(Textbook, remembers: true).GetType("Grammar")!.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.Single(static type => type.Name.StartsWith("CallEnds", StringComparison.Ordinal));
		var slot  = store.GetMethod("Slot", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Func<long, int, int>>();
		var mask  = (1 << 25) - 1;

		// As Ask makes them, a rule's number under the place; and as Returned makes them, a reading's over the ending.
		var places  = Enumerable.Range(0, 1 << 20).SelectMany(static at => Enumerable.Range(0, 4).Select(rule => ((long)at << 16 | (long)rule) + 1));
		var endings = Enumerable.Range(0, 1 << 10).SelectMany(static round => Enumerable.Range(0, 1 << 12).Select(end => ((long)round << 32 | (uint)end) + 1));

		foreach (var keys in new[] { places, endings })
		{
			var count   = 0;
			var upper   = 0;
			var outside = 0;

			foreach (var key in keys)
			{
				var at = slot(key, mask);

				count++;

				if (at < 0 || at > mask)
					outside++;
				else if (at > mask >> 1)
					upper++;
			}

			Assert.Equal(0, outside);
			Assert.InRange((double)upper / count, 0.45, 0.55);
		}
	}

	/// <summary>
	/// A store is written only into an engine that asks it at a call: none into a parser of the shipped packages whose
	/// recursive rules are read by a scanner wherever they are called, as the nested comment of SQL's trivia is.
	/// </summary>
	[Theory]
	[InlineData("DotGram.Sql")]
	[InlineData("DotGram.Web")]
	[InlineData("DotGram.Finance")]
	[InlineData("DotGram.ExpressionLanguage")]
	[InlineData("DotGram.QueryLanguage")]
	public void A_store_is_written_only_where_a_call_asks_it(string package)
	{
		var sources = FrameworkTextTests.GeneratedSources(FrameworkTextTests.Built("DotGramNewest", package));
		var written = 0;

		foreach (var (name, source) in sources)
		{
			if (!source.Contains("sealed class CallEnds", StringComparison.Ordinal))
				continue;

			written++;

			Assert.True(source.Contains("ends?.Answered(", StringComparison.Ordinal), name + " writes a store that no call asks.");
		}

		// The one shipped grammar whose lexer reads a nest once per alternative remembers its endings.
		Assert.Equal(package == "DotGram.ExpressionLanguage" ? 1 : 0, written);
	}

	/// <summary>Where nothing reaches itself, or the endings are not asked for, the engine is written as it was, without a store.</summary>
	[Fact]
	public void Without_a_recursive_token_or_the_request_nothing_is_written()
	{
		const string flat =
			"trivia = { ' '* }\n" +
			"namespace Lexical\n" +
			"{\n" +
			"\ttrivia = none\n" +
			"\tWord : @string = \"#\" & a: Name => @(a)\n" +
			"\tName : @string = ['a'..'z']+\n" +
			"}\n" +
			"Start : @string = n: Lexical.Word & eof => @(n)\n" +
			"parse Start\n";

		Assert.DoesNotContain("CallEnds", Source(flat, remembers: true), StringComparison.Ordinal);
		Assert.DoesNotContain("CallEnds", Source(Textbook, remembers: false), StringComparison.Ordinal);
		Assert.Contains("CallEnds", Source(Textbook, remembers: true), StringComparison.Ordinal);
	}

	/// <summary>The counts the answers are held alike from: the first call taken back, a few, the default, and none.</summary>
	static readonly int?[] Afters = [-1, 0, 3, null, int.MaxValue];

	static IEnumerable<string> Every(string alphabet, int length)
	{
		if (length == 0)
		{
			yield return "";

			yield break;
		}

		foreach (var shorter in Every(alphabet, length - 1))
			foreach (var one in alphabet)
				yield return shorter + one;
	}

	/// <summary>What a reading answered, as <see cref="Read"/> says it, or what it threw.</summary>
	static string Answered(Assembly assembly, string input, int? after)
	{
		try
		{
			return Read(assembly, input, after);
		}
		catch (Exception thrown) when ((thrown.InnerException ?? thrown) is NullReferenceException or InvalidCastException)
		{
			return "threw " + (thrown.InnerException ?? thrown).GetType().Name;
		}
	}

	/// <summary>What a reading answered: success and value, or the refusal and where it stood.</summary>
	static string Read(Assembly assembly, string input, int? after)
	{
		SetAfter(assembly, after);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return match.IsSuccess ? "value " + match.Value : $"refused at {match.Position}: {match.Error}";
	}

	static (bool IsSuccess, object? Value, string? Error, long Position) Matched(Assembly assembly, string input, int? after)
	{
		SetAfter(assembly, after);

		return EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);
	}

	/// <summary>The steps the engine took over <paramref name="input"/>.</summary>
	static long Steps(Assembly assembly, string input, int? after)
	{
		SetAfter(assembly, after);

		var counters = Counters(assembly, "SteppedValue");

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Assert.True(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess, input);

		return counters.Sum(static counter => (long)counter.GetValue(null)!);
	}

	static List<FieldInfo> Counters(Assembly assembly, string prefix)
	{
		var host = assembly.GetType("Grammar")!;

		return [.. host.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public).Append(host)
			.SelectMany(static type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static))
			.Where(field => field.Name.StartsWith(prefix, StringComparison.Ordinal) && field.FieldType == typeof(long))];
	}

	/// <summary>
	/// The count of calls taken back before a reading begins again remembering, where the build lets a test set it:
	/// that many exactly, or, where none is said, the default and the default more for each character.
	/// </summary>
	static void SetAfter(Assembly assembly, int? after)
	{
		var store = assembly.GetType("Grammar")!.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.SingleOrDefault(static type => type.Name.StartsWith("CallEnds", StringComparison.Ordinal));

		if (store?.GetField("After", BindingFlags.NonPublic | BindingFlags.Static) is not { IsLiteral: false } field)
			return;

		field.SetValue(null, after ?? Default);
		store.GetField("AfterEach", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, after is null ? DefaultEach : 0);
	}

	/// <summary>The count a reading begins again remembering after, where nothing sets it, and how many more a character.</summary>
	const int Default = 4096, DefaultEach = 4;

	static readonly Dictionary<(string, bool, bool, bool), Assembly> _compiled = [];

	static Assembly Compiled(string grammar, bool remembers, bool counts = false, bool checks = false)
	{
		lock (_compiled)
		{
			if (!_compiled.TryGetValue((grammar, remembers, counts, checks), out var assembly))
			{
				var result  = Compilation(grammar, remembers, counts);
				var symbols = new List<string>();

				if (counts)
					symbols.Add("DOTGRAM_COUNTS");

				if (checks)
					symbols.Add("DOTGRAM_CHECKS");

				_compiled[(grammar, remembers, counts, checks)] = assembly = EmittedCode.Compile(
					result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: symbols);
			}

			return assembly;
		}
	}

	static string Source(string grammar, bool remembers)
	{
		return string.Concat(Compilation(grammar, remembers, counts: false).Sources.Select(static one => one.Text));
	}

	static GramCompilation Compilation(string grammar, bool remembers, bool counts)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName        = "Grammar",
			CSharpScanner    = RoslynCSharpScanner.Instance,
			SymbolResolver   = Resolver(),
			Lexical          = true,
			CountRules       = counts,
			RememberCallEnds = remembers,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return result;
	}

	/// <summary>What the generator asks C# questions of: the host as a build would have it.</summary>
	static RoslynSymbolResolver Resolver()
	{
		var host = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
			"Host",
			[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public partial class Grammar { }")],
			EmittedCode.References);

		return new RoslynSymbolResolver(host, "Grammar");
	}
}
