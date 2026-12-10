using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A choice whose last alternative may read nothing, where no other alternative can begin with what
/// the last one or what follows the choice begins with: it needs no way back. Every answer is the
/// parser's without the proof and the reference interpreter's, and a long chain refused after its
/// last term is read in rule entries linear in its length.
/// </summary>
/// <remarks>
/// <para>
/// The shape is right recursion with a way out, <c>R = T &amp; '^' &amp; R | T</c>, which the normalizer
/// folds into <c>T &amp; ('^' &amp; R | )</c>. Before <c>';'</c> the way into that choice was kept, and
/// <c>1^1^…^1)</c> was read again from its start once for every <c>'^'</c>: rule entries grew with the
/// square of the chain.
/// </para>
/// <para>
/// Two rows hold where the proof must not apply: what follows can begin with what an earlier
/// alternative begins with, and trivia in front of every alternative and of what follows. There the
/// way stays, and the answers are the same.
/// </para>
/// </remarks>
public sealed class NullableLastChoiceTests
{
	/// <param name="Linear">Whether the choice is settled, and a long chain is refused in linear rule entries.</param>
	/// <param name="Chain">A chain of <paramref name="Chain"/>'s text, refused after its last term, for the ladder.</param>
	/// <param name="Last">The term that ends the chain before the refused ')'.</param>
	/// <param name="Recovers">Whether a repetition in it recovers, which the reference interpreter does not read: held to the parser without the proof only.</param>
	sealed record Row(string Name, string Grammar, string[] Pieces, bool Linear, string Chain = "1^", string Last = "1", bool Recovers = false);

	static readonly Row[] Rows =
	[
		new("right recursion before a stop", """
			R     = T & '^' & R | T
			T     = ['0'..'9']
			Start = R & ';'
			""", ["1", "2", "^", ";", ")"], true),

		new("right recursion that builds values", """
			R     : @int = l: T & '^' & r: R => @(l + r) | t: T => @(t)
			T     : @int = ['0'..'9'] => @(1)
			Start : @int = r: R & ';' => @(r)
			""", ["1", "2", "^", ";", ")"], true),

		new("three alternatives, the last reading nothing more", """
			R     = T & '^' & R | T & '+' & R | T
			T     = ['0'..'9']
			Start = R & ';'
			""", ["1", "^", "+", ";", ")"], true),

		new("a last alternative that may read a character", """
			X     = 'a' & X | ('b')?
			Start = X & ';'
			""", ["a", "b", ";", ")"], true, "a", "a"),

		new("what follows begins with the operator", """
			R     = T & '^' & R | T
			T     = ['0'..'9']
			Start = R & ('^' & '!')? & ';'
			""", ["1", "^", "!", ";", ")"], false),

		new("a keyword under wordboundary", """
			wordboundary = ['a'..'z']

			R     = T & "or" & R | T
			T     = ['0'..'9']
			Start = R & "end" & ';'
			""", ["1", "or", "end", "o", ";", ")", "a"], true, "1or"),

		// What follows recovers: a turn that recovers ends on its synchronization, which no first set
		// says; the proof must hold, or not be made, with that after the choice.
		new("a repetition that recovers right after the choice", """
			R     = T & '^' & R | T
			T     = ['0'..'9']
			Item  = ['a'..'z']+ recover ';'
			Start = R & Item* & '!'
			""", ["1", "^", "a", "b", ";", "!", ")"], false, Recovers: true),

		new("a repetition that recovers after a stop", """
			R     = T & '^' & R | T
			T     = ['0'..'9']
			Item  = ['a'..'z']+ recover ';'
			Start = R & ';' & Item* & '!'
			""", ["1", "^", "a", "b", ";", "!", ")"], false, Recovers: true),

		// The last alternative begins as the first does: after the first held, the way back to the last is
		// what reads `a` alone and leaves the `d` to what follows (Y keeps its `d`: braces; a class, not `'a'`,
		// so that the shared head is not factored out).
		new("a last alternative that begins as an earlier one", """
			X     = 'a' & Y | ['a'..'b']?
			Y     = { 'd'? }
			Start = X & 'd' & ';'
			""", ["a", "b", "d", ";", ")"], false),

		new("what follows begins with the operator and a term", """
			R     = T & '^' & R | T
			T     = ['0'..'9']
			Start = R & '^' & T & '!'
			""", ["1", "^", "!", ";", ")"], false),

		new("trivia before every alternative and what follows", """
			trivia = { ' '* }

			R     = T & '^' & R | T
			T     = ['0'..'9']
			Start = R & ';'
			""", ["1", " ", "^", ";", ")"], false),
	];

	public static TheoryData<string> Names => new(Rows.Select(static row => row.Name));

	public static TheoryData<string> Settled => new(Rows.Where(static row => row.Linear).Select(static row => row.Name));

	/// <summary>
	/// Every input answered by the parser with the proof as by the parser without it — whether, how far,
	/// the value and the message — by methods and by the engine; and accepted or refused as the
	/// reference interpreter says.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_without_the_proof_and_as_the_reference_answers_it(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var graph   = Normalized(grammar);
		var start   = graph.Rules.First(static rule => rule.Name == "Start");
		var differ  = Differences(row, grammar, row.Recovers ? null : (graph, start));

		Assert.True(differ.Count == 0, string.Join("\n", differ));
	}

	/// <summary>
	/// With what follows the choice left out of the proof, the way back to the last alternative is not
	/// written where what follows begins with the operator, and <c>1^1!</c> — which needs it, to leave the
	/// <c>^1</c> to what follows — is refused: the differential sees a proof missing its premise.
	/// </summary>
	[Fact]
	public void With_what_follows_left_out_an_answer_changes_and_the_differential_sees_it()
	{
		var row     = Rows.Single(static one => one.Name == "what follows begins with the operator and a term");
		var grammar = row.Grammar + "\nparse Start\n";

		Assert.Empty(Differences(row, grammar, null));

		DotGram.Grammar.Plan.WriteProofs.FollowingUnasked.Value = true;

		try
		{
			var differ = Differences(row, grammar, null);

			TestContext.Current.SendDiagnosticMessage(string.Join("\n", differ.Take(3)));

			Assert.NotEmpty(differ);
		}
		finally
		{
			DotGram.Grammar.Plan.WriteProofs.FollowingUnasked.Value = false;
		}
	}

	static List<string> Differences(Row row, string grammar, (RecognitionGraph Graph, RuleSymbol Start)? reference)
	{
		var differ = new List<string>();

		foreach (var (direct, carrier) in Doors)
		{
			var parser = EmittedCode.Compile(Source(grammar, direct, counts: false, proof: true, carrier: carrier));
			var plain  = EmittedCode.Compile(Source(grammar, direct, counts: false, proof: false, carrier: carrier));
			var door   = (direct ? "reader" : "engine") + ", " + carrier;

			foreach (var input in Inputs(row))
			{
				var got      = Answer(parser, input);
				var expected = Answer(plain, input);

				if (got != expected && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\": without the proof {expected} | with it {got}");

				if (reference is not { } held)
					continue;

				var parses = ReferenceInterpreter.Parses(held.Graph, held.Start, input);

				if (!got.StartsWith(parses ? "True" : "False", StringComparison.Ordinal) && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\": the reference says {parses}, the parser {got}");
			}
		}

		return differ;
	}

	/// <summary>The renderings every input is read by: the reader and the engine, each with both carriers.</summary>
	static readonly (bool Direct, CarrierKind Carrier)[] Doors =
	[
		(true,  CarrierKind.Immediate),
		(true,  CarrierKind.Deferred),
		(false, CarrierKind.Immediate),
		(false, CarrierKind.Deferred),
	];

	/// <summary>
	/// A long chain refused after its last term: read in rule entries linear in its length with the
	/// proof, and in entries that grow with its square without it — the ladder the proof was made for.
	/// </summary>
	[Theory]
	[MemberData(nameof(Settled))]
	public void A_long_chain_refused_after_its_last_term_is_read_in_entries_linear_in_its_length(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var with    = Ladder(EmittedCode.Compile(Source(grammar, direct: true, counts: true, proof: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]), row);
		var without = Ladder(EmittedCode.Compile(Source(grammar, direct: true, counts: true, proof: false), "Grammar", symbols: ["DOTGRAM_COUNTS"]), row);

		TestContext.Current.SendDiagnosticMessage($"{name}: with the proof {string.Join(", ", with)}; without it {string.Join(", ", without)}");

		Assert.True(Growth(with).All(static ratio => ratio <= 2.3), $"{name}: entries grew more than linearly: " + string.Join(", ", with));
		Assert.True(Growth(without).All(static ratio => ratio >= 3.5), $"{name}: without the proof the ladder no longer grows with the square, so it proves nothing: " + string.Join(", ", without));
	}

	/// <summary>The rule entries of a chain of 128, 256, 512 and 1,024 terms, refused at a ')' after it.</summary>
	static long[] Ladder(Assembly parser, Row row)
	{
		return [.. new[] { 128, 256, 512, 1024 }.Select(n => Entries(parser, string.Concat(Enumerable.Repeat(row.Chain, n)) + row.Last + ")"))];
	}

	static IEnumerable<double> Growth(long[] ladder)
	{
		for (var i = 1; i < ladder.Length; i++)
			yield return (double)ladder[i] / ladder[i - 1];
	}

	/// <summary>Everything a publication answers, as one line: whether, how far, the value and the message.</summary>
	static string Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return $"{match.IsSuccess} {match.Position} {match.Value} {match.Error}";
	}

	/// <summary>The entries to every rule, reading one input that is refused.</summary>
	static long Entries(Assembly assembly, string input)
	{
		var type     = assembly.GetType("Grammar")!;
		var counters = new[] { type }
			.Concat(type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
			.SelectMany(static one => one.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && field.Name.StartsWith("CountEntered_", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

		return counters.Sum(static one => (long)one.GetValue(null)!);
	}

	/// <summary>Every piece alone and around a term, and random runs of the pieces.</summary>
	static IEnumerable<string> Inputs(Row row)
	{
		var random = new Random(20261209 + row.Name.Length);
		var made   = new HashSet<string>(StringComparer.Ordinal) { "", "1;", "1^1;", "1^1^1;", "1^;", "^1;", "1^1)", "1+1^1;", "1^!;", "1^1^!;", "1 ^ 1 ;", "ab;", "aab;", "a;", "b;", "aa)", "ad;", "aad;", "add;", "1or1end;", "1end;", "1or;", "1^a;!", "1^ab!", "1;a;!", "1^1!", "1^1^1!" };

		foreach (var piece in row.Pieces)
		{
			made.Add(piece);
			made.Add(piece + ";");
			made.Add("1" + piece + "1;");
		}

		for (var i = 0; i < 1500; i++)
		{
			var built = new StringBuilder();

			for (var length = random.Next(1, 9); length > 0; length--)
				built.Append(row.Pieces[random.Next(row.Pieces.Length)]);

			made.Add(built.ToString());
		}

		return made;
	}

	static string Source(string grammar, bool direct, bool counts, bool proof, CarrierKind carrier = CarrierKind.Auto)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName          = "Grammar",
			CSharpScanner      = RoslynCSharpScanner.Instance,
			Direct             = direct,
			CountRules         = counts,
			SettleNullableLast = proof,
			Carrier            = carrier,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return Assert.Single(result.Sources).Text;
	}

	static RecognitionGraph Normalized(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}
}
