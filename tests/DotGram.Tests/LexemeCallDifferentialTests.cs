using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Calls of lexemes — rules with a scanner, some saying their own refusal (§4's <c>on fail</c>) — under
/// repetitions, choices, atomic groups, counts and looks, read in every rendering and through every kind of
/// publication, against the executable semantics and against each other.
/// </summary>
/// <remarks>
/// <para>
/// What a call of such a rule is depends on where it is read. Outside the trivia and the looks the engine scans
/// first and reads the rule where the scan refused, in place or entered on the arena where the rule says its own
/// refusal; a lowered method scans it; the direct reader reads it in place. The analyses that let a construct keep
/// its state in locals reason about how the call fails, and once took every call of a rule with a scanner for a
/// single scan: a repetition over a lexeme that said its own refusal ended by refusing the whole reading, or did not
/// compile (CS0103), in the engine's <c>parse</c> and in a <c>find</c> of every rendering, which reads through the
/// state machine whatever the rendering.
/// </para>
/// <para>
/// The differentials beside this one did not reach it, each for want of one axis: the reference differential reads
/// one rendering, the direct reader's, and only <c>parse</c>; the readers' differential holds the direct reader to
/// the engine but never generates <c>on fail</c>, nor a <c>find</c> or a <c>yield</c>, and it skips a grammar whose
/// emitted code does not compile. Here every one of the eight renderings (lexical or not, direct or not, buffered or
/// not) is read through <c>parse</c>, <c>find</c> and <c>yield</c>, half the lexemes say their own refusal, and
/// emitted code that does not compile cleanly fails.
/// </para>
/// <para>
/// Seeded, so a failure is a failure again tomorrow, and the seed and the grammar are in the message.
/// </para>
/// </remarks>
public sealed class LexemeCallDifferentialTests
{
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void Lexeme_calls_read_alike_in_every_rendering_and_publication(int seed)
	{
		var failures = Differential(seed, grammars: 6);

		Assert.True(failures.Count == 0, string.Join("\n\n", failures));
	}

	/// <summary>
	/// The shape the differential was written for, pinned: a repetition, an optional and an atomic group over a lexeme
	/// that says its own refusal and whose scan cannot say all of it (a class among its alternatives), published as a
	/// <c>parse</c> the engine reads and as a <c>find</c>. And a look over one inside an atomic group: the group asks
	/// whether the look keeps its way back in locals as the look's compile does, from inside the look, where the call
	/// is one scan; asked from outside, the look went on the arena under a group that thought it silent, and <c>a;</c>
	/// was refused.
	/// </summary>
	[Theory]
	[InlineData("P on fail \"x\" = ['a'..'b'] | 'c' & 'd'\nStart = (P & ',')* & ';' | '(' & Start & ')'\n")]
	[InlineData("P on fail \"x\" = ['a'..'b'] | 'c' & 'd'\nStart = P+ & ';' | '(' & Start & ')'\n")]
	[InlineData("P on fail \"x\" = ['a'..'b'] | 'c' & 'd'\nStart = (P & ','){1,2} & ';' | '(' & Start & ')'\n")]
	[InlineData("P on fail \"x\" = ['a'..'b'] | 'c' & 'd'\nStart = (P & ',')? & ';' | '(' & Start & ')'\n")]
	[InlineData("P on fail \"x\" = ['a'..'b'] | 'c' & 'd'\nStart = { P & ',' | 'c' } & ';' | '(' & Start & ')'\n")]
	[InlineData("P on fail \"x\" = ['a'..'b'] | 'c' & 'd'\nStart = { ?!P & 'c' | 'a' } & ';' | '(' & Start & ')'\n")]
	public void A_repetition_over_a_lexeme_saying_its_refusal_reads_as_written(string rules)
	{
		var failures = new List<string>();

		Check(rules + "parse Start\nfind Start\n", recovers: false, failures, ["", ";", "a;", "a,;", "a,cd,;", "c;", "cd,;", "(;)", "(a,;)", "zz a,; zz", "ab;", "a,b;"]);

		Assert.True(failures.Count == 0, string.Join("\n\n", failures));
	}

	/// <summary>
	/// What the plan made of a call before the analysis asked how the call is read, kept: each shape is compiled as it
	/// was, and each would be compiled otherwise were one of the questions asked under other modes than the code it
	/// decides is written in. The text is asked, as nothing a parser answers tells the forms apart.
	/// </summary>
	/// <remarks>
	/// <list type="bullet">
	/// <item>A look over a lexeme that says its own refusal, inside an atomic group: the group keeps its way back in
	/// locals, since the look is asked of from inside its doors, where the call is one scan.</item>
	/// <item>A publication whose rule calls a rule with a scanner whose body is not silent read in place: lowered, as
	/// the lowered method scans the call; a lowered method with a value likewise.</item>
	/// <item>The trivia called by the grammar where a reading counts its readings of it (input read through a buffer,
	/// so no scanner): its call is an entry on the arena, so the repetition around it is no loop in locals.</item>
	/// </list>
	/// </remarks>
	[Fact]
	public void The_plan_of_a_call_is_asked_as_the_call_is_written()
	{
		var look = Generated(
			"P on fail \"x\" = ['a'..'b'] | 'c' & 'd'\nStart = { ?!P & 'c' | 'a' } & ';' | '(' & Start & ')'\nparse Start\n",
			direct: false, buffered: false);

		Assert.DoesNotContain("new ParserEntry(ParserEntry.Atomic", look, StringComparison.Ordinal);
		Assert.DoesNotContain("new ParserEntry(ParserEntry.Lookahead", look, StringComparison.Ordinal);

		var lowered = Generated("R1 = { ('b'{2} | 'a')? }\nStart = 'x' & R1 & 'y'\npositional parse Start\n", direct: true, buffered: false);

		Assert.Contains("static int RecAt_DotGram_Start(", lowered, StringComparison.Ordinal);

		var valued = Generated(
			"R1 = { ('b'{2} | 'a')? }\nStart : @string = t: ('x' & R1 & 'y') => @(t)\nparse Start\n",
			direct: false, buffered: false);

		Assert.DoesNotContain("entries.Add(", valued, StringComparison.Ordinal);

		var counted = Generated(
			"trivia = S*\nS = ' '\nStart = ('b' & trivia & ',')* & ';' & S? | '(' & Start & ')'\nparse Start\n",
			direct: false, buffered: true);

		Assert.Contains("seaming++;", counted, StringComparison.Ordinal);
		Assert.DoesNotContain("turn0 = p;", counted, StringComparison.Ordinal);
	}

	static string Generated(string grammar, bool direct, bool buffered)
	{
		var result = GramCompiler.Compile(
			grammar,
			new GramCompilerOptions
			{
				ClassName      = "Grammar",
				Direct         = direct,
				BufferedInput  = buffered,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var text = string.Concat(result.Sources.Select(static one => one.Text));

		EmittedCode.Image(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		return text;
	}

	static List<string> Differential(int seed, int grammars)
	{
		var random   = new Random(seed * 7907);
		var failures = new List<string>();
		var compiled = 0;

		for (var tried = 0; compiled < grammars; tried++)
		{
			Assert.True(tried < grammars * 20, $"seed {seed}: only {compiled} of {tried} generated grammars compiled.");

			var (grammar, recovers) = Generate(random);

			if (Refused(grammar))
				continue;

			var inputs = new List<string> { "" };

			for (var i = 0; i < 40; i++)
				inputs.Add(Input(random));

			var before = failures.Count;

			if (Check(grammar, recovers, failures, inputs))
				compiled++;

			for (var i = before; i < failures.Count; i++)
				failures[i] = $"seed {seed}: " + failures[i];

			if (failures.Count >= 3)
				break;
		}

		return failures;
	}

	/// <summary>
	/// Reads every input in every rendering through every publication the grammar has, and adds a line to
	/// <paramref name="failures"/> for each answer that differs from the semantics or from the first rendering's.
	/// False where no rendering compiled the grammar.
	/// </summary>
	static bool Check(string grammar, bool recovers, List<string> failures, IReadOnlyList<string> inputs)
	{
		var graph   = recovers ? null : Normalized(grammar);
		var start   = graph?.Rules.First(static rule => rule.Name == "Start");
		var items   = graph?.Rules.FirstOrDefault(static rule => rule.Name == "Items");
		var answers = new List<(string Rendering, Dictionary<string, string> Answers)>();

		foreach (var (lexical, direct, buffered) in Renderings())
		{
			var name   = $"lexical {lexical}, direct {direct}, buffered {buffered}";
			var result = GramCompiler.Compile(
				grammar,
				new GramCompilerOptions
				{
					ClassName      = "Grammar",
					Lexical        = lexical,
					Direct         = direct,
					BufferedInput  = buffered,
					SymbolResolver = PermissiveSymbolResolver.Instance,
					CSharpScanner  = RoslynCSharpScanner.Instance,
				});

			// A rendering the grammar is refused in is not this test's question; one whose code does not
			// compile cleanly is (EmittedCode.Image).
			if (result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error))
				continue;

			byte[] image;

			try
			{
				image = EmittedCode.Image(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
			}
			catch (Xunit.Sdk.XunitException thrown)
			{
				failures.Add($"{name}: {First(thrown.Message)}\n{grammar}");

				return true;
			}

			var read = new Dictionary<string, string>();

			CollectibleContext.Run(
				nameof(LexemeCallDifferentialTests),
				image,
				assembly =>
				{
					var type = assembly.GetType("Grammar")!;

					foreach (var input in inputs)
						foreach (var (kind, answer) in Ask(type, input))
							read[$"{kind} \"{input}\""] = answer;
				});

			answers.Add((name, read));
		}

		if (answers.Count == 0)
			return false;

		// Each rendering against the semantics, where they say: whether the whole input is a Start or the Items,
		// and what a find finds, which is the first reading at each place a reading begins. Over a spaced grammar a
		// find is held to the other renderings only: it reads the trivia before a reading and does not give it
		// back, where the semantics and a reading from a position do (not this test's question).
		if (graph is not null)
			foreach (var input in inputs)
			{
				var expected = new Dictionary<string, string>
				{
					[$"parse \"{input}\""] = ReferenceInterpreter.Parses(graph, start!, input) ? "Success" : "Refused",
				};

				if (graph.Trivia.Count == 0)
					expected[$"find \"{input}\""] = Found(graph, start!, input);

				if (items is not null)
					expected[$"yield \"{input}\""] = ReferenceInterpreter.Parses(graph, items, input) ? "Success" : "Refused";

				foreach (var (rendering, read) in answers)
					foreach (var (key, value) in expected)
						if (read.TryGetValue(key, out var answer) && Verdict(answer) != value)
						{
							failures.Add($"{rendering}: {key} answered {answer}, the semantics say {value}\n{grammar}");

							return true;
						}
			}

		// And every rendering against the first, in full: values, positions, the elements yielded.
		var (firstRendering, first) = answers[0];

		foreach (var (rendering, read) in answers.Skip(1))
			foreach (var (key, answer) in first)
				if (read.TryGetValue(key, out var other) && other != answer && !(key.StartsWith("parse", StringComparison.Ordinal) && Verdict(other) == "Refused" && Verdict(answer) == "Refused"))
				{
					failures.Add($"{key}: {firstRendering} answered {answer}, {rendering} answered {other}\n{grammar}");

					return true;
				}

		return true;
	}

	/// <summary>
	/// What each publication answers for one input, by kind: <c>parse</c> (whether, and the text where it is read),
	/// <c>find</c> (where each found one begins and ends) and <c>yield</c> (the elements, or what was thrown), over a
	/// string and over a reader where the publication takes one.
	/// </summary>
	static IEnumerable<(string Kind, string Answer)> Ask(Type type, string input)
	{
		if (type.GetMethod("TryParseStart", [typeof(string)]) is { } parse)
		{
			var match = parse.Invoke(null, [input])!;

			yield return ("parse", Shown(match));
		}

		foreach (var (form, argument) in Forms(input))
			if (type.GetMethod("FindStart", [form]) is { } find)
			{
				var found = new StringBuilder();

				try
				{
					foreach (var match in (System.Collections.IEnumerable)find.Invoke(null, [argument()])!)
						found.Append(Read<int>(match, "Position")).Append('+').Append(Read<int>(match, "Length")).Append(' ');
				}
				catch (TargetInvocationException thrown)
				{
					found.Append("threw " + thrown.InnerException!.GetType().Name);
				}

				yield return (form == typeof(string) ? "find" : "find reader", found.ToString().TrimEnd());
			}

		foreach (var (form, argument) in Forms(input))
			if (type.GetMethod("EachItem", [form]) is { } each)
			{
				var elements = new StringBuilder("Success");

				try
				{
					foreach (var element in (System.Collections.IEnumerable)each.Invoke(null, [argument()])!)
						elements.Append(" [").Append(element).Append(']');
				}
				catch (Exception thrown) when (thrown is FormatException || thrown.InnerException is FormatException)
				{
					elements.Clear().Append("Refused");
				}

				yield return (form == typeof(string) ? "yield" : "yield reader", elements.ToString());
			}
	}

	static IEnumerable<(Type Form, Func<object> Argument)> Forms(string input)
	{
		yield return (typeof(string), () => input);
		yield return (typeof(TextReader), () => new StringReader(input));
	}

	static string Shown(object match)
	{
		return Read<bool>(match, "IsSuccess")
			? $"Success {Read<int>(match, "Position")}+{Read<int>(match, "Length")}"
			: $"Refused {match.GetType().GetProperty("Outcome")!.GetValue(match)}";
	}

	static T Read<T>(object match, string member)
	{
		return (T)Convert.ChangeType(match.GetType().GetProperty(member)!.GetValue(match)!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>An answer as the semantics give it: success or refusal for a <c>parse</c> or a <c>yield</c>, and a find's list whole.</summary>
	static string Verdict(string answer)
	{
		return answer.StartsWith("Success", StringComparison.Ordinal) ? "Success" :
			answer.StartsWith("Refused", StringComparison.Ordinal)    ? "Refused" :
			answer;
	}

	/// <summary>What <c>find</c> finds by the semantics: the first reading at each place, from where the last one ended.</summary>
	static string Found(RecognitionGraph graph, RuleSymbol start, string input)
	{
		var found = new StringBuilder();

		for (var at = 0; at <= input.Length;)
		{
			var end = ReferenceInterpreter.Reads(graph, start, input, at);

			if (end < 0)
			{
				at++;

				continue;
			}

			found.Append(at).Append('+').Append(end - at).Append(' ');
			at = end > at ? end : at + 1;
		}

		return found.ToString().TrimEnd();
	}

	static IEnumerable<(bool Lexical, bool Direct, bool Buffered)> Renderings()
	{
		foreach (var lexical in new[] { false, true })
			foreach (var direct in new[] { true, false })
				foreach (var buffered in new[] { false, true })
					yield return (lexical, direct, buffered);
	}

	static string First(string message)
	{
		var lines = message.Split('\n');

		return string.Join("\n", lines.Take(4));
	}

	// ── The generator ────────────────────────────────────────────────────────────

	/// <summary>
	/// A grammar of lexemes and a <c>Start</c> that calls them under the constructs that keep their state in
	/// locals, published as some of <c>parse</c>, <c>find</c> and a <c>yield</c> of the <c>Start</c>s in a row;
	/// whether it holds a <c>recover</c>, which the semantics do not read.
	/// </summary>
	static (string Grammar, bool Recovers) Generate(Random random)
	{
		var text     = new StringBuilder();
		var lexemes  = random.Next(1, 4);
		var recovers = false;

		if (random.Next(4) == 0)
			text.AppendLine("trivia = ' '*");

		// A lexeme calls only those after it, so nothing recurses through a scanner.
		for (var i = lexemes; i >= 1; i--)
		{
			var says = random.Next(3) != 0 ? $" on fail \"no L{i}\"" : "";

			text.AppendLine($"L{i}{says} = {Lexeme(random, i, lexemes)}");
		}

		var alternatives = new List<string>();

		for (var i = 0; i < random.Next(1, 3); i++)
		{
			var operands = new List<string>();

			for (var j = 0; j < random.Next(1, 3); j++)
				operands.Add(Operand(random, lexemes, ref recovers));

			operands.Add(random.Next(3) == 0 ? "eof" : "';'");
			alternatives.Add(string.Join(" & ", operands));
		}

		// Read again inside itself, which keeps the publication on the engine: a method lowered out of it reads a
		// call as the analysis that chose the method did.
		if (random.Next(4) != 0)
			alternatives.Add("'(' & Start & ')'");

		text.AppendLine("Start = " + string.Join(" | ", alternatives));

		var kinds = random.Next(1, 8);

		if ((kinds & 1) != 0)
			text.AppendLine("parse Start");

		if ((kinds & 2) != 0)
			text.AppendLine("find Start");

		if ((kinds & 4) != 0)
		{
			text.AppendLine("Item : @string = c: Start => @(c)");
			text.AppendLine("Items : @string[] = { Item* }");
			text.AppendLine("parse Items as EachItem yield : @string");
		}

		return (text.ToString(), recovers);
	}

	/// <summary>A lexeme's body: mostly a choice its scan cannot word alone (a class, or more than one character), sometimes one it can.</summary>
	static string Lexeme(Random random, int index, int count)
	{
		var atoms = new List<string> { "['a'..'b']", "'c' & 'd'", "\"cd\"", "['a'..'b']+", "'a' & ['b'..'c']", "'c'", "'x'" };

		if (index < count)
			atoms.Add($"L{random.Next(index + 1, count + 1)}");

		string Atom()
		{
			return atoms[random.Next(atoms.Count)];
		}

		return random.Next(6) switch
		{
			0 => $"{Atom()} | {Atom()}",
			1 => $"{Atom()} | {Atom()} | {Atom()}",
			2 => $"{{ {Atom()} | {Atom()} }}",
			3 => $"{Atom()} & {Atom()}",
			4 => $"({Atom()})+",
			_ => "['a'..'b'] | 'c' & 'd'",
		};
	}

	/// <summary>A call of a lexeme under one of the constructs whose failure path the analyses reason about.</summary>
	static string Operand(Random random, int lexemes, ref bool recovers)
	{
		var l = $"L{random.Next(1, lexemes + 1)}";
		var m = $"L{random.Next(1, lexemes + 1)}";

		switch (random.Next(14))
		{
			case 0:  return $"({l} & ',')*";
			case 1:  return $"{l}+";
			case 2:  return $"{l}*";
			case 3:  return $"({l} & ','){{1,2}}";
			case 4:  return $"({l}){{2}}";
			case 5:  return $"({l} & 'x' | {m} & 'y')";
			case 6:  return $"({l} | {m} & ',')";
			case 7:  return $"{{ {l} & ',' | {m} }}";
			case 8:  return $"?={l} & {m}";
			case 9:  return $"(?!{l} & any)*";
			case 10: return $"({l} & ',')?";
			case 11: return l;

			case 12:
				recovers = true;

				return $"({l} & ',')* recover ','";

			default: return $"(({l} & ',')* & {m})*";
		}
	}

	/// <summary>Whether the grammar's own stages refuse it, without generating anything.</summary>
	static bool Refused(string grammar)
	{
		var parsed = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);
		var model  = GrammarBinder.Bind(parsed.File, own: grammar.Length);
		var graph  = GrammarNormalizer.Normalize(model, scanner: RoslynCSharpScanner.Instance);

		return parsed.Diagnostics.Concat(model.Diagnostics).Concat(graph.Diagnostics)
			.Any(static one => one.Severity == GramSeverity.Error);
	}

	static readonly string[] Pieces = ["a", "b", "c", "d", "cd", ",", ";", "(", ")", "x", "y", " ", "z"];

	static string Input(Random random)
	{
		var text = new StringBuilder();

		for (var i = random.Next(0, 7); i > 0; i--)
			text.Append(Pieces[random.Next(Pieces.Length)]);

		return text.ToString();
	}

	static RecognitionGraph Normalized(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}
}
