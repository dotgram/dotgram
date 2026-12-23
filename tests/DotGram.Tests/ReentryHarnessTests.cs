using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The check on a rule that comes back to itself through a recognizer that does not move — cut at once where nothing
/// is read after the call back, and nothing elsewhere — held to the parser without it: wherever that parser answers,
/// the checked one answers the same — verdict, position and message — in every reading form; where it goes round for
/// ever, the checked one ends where it cuts, and is the same parser, character for character, where it does not.
/// </summary>
/// <remarks>
/// <para>
/// The oracle is the same grammar compiled with the check off (<see cref="Reentry.Unchecked"/>), its recognizers
/// counting their calls and throwing past a cap no answer that ends comes near: that is what going round for ever is
/// taken to be. The grammars are small and many: one and two recursive alternatives in either order, segments after
/// the call that read something or may read nothing, an operand before it that may read nothing, mutual recursion,
/// recursion in a repetition and in lookaheads of either sign, in the rule and in another rule of the cycle, a
/// recognizer that stands at some positions only, sequential entries, a rule read at a strength. The inputs are every
/// string up to a length over each grammar's alphabet.
/// </para>
/// <para>
/// Run on request (<c>DOTGRAM_REENTRY_HARNESS=1</c>; <c>DOTGRAM_REENTRY_HARNESS_OUT</c> for the report): it compiles
/// thousands of parsers. <c>Fixtures</c> runs the short list on every request too.
/// </para>
/// <para>
/// A rule read past a recognizer that stands, as the left recursion it is without it (GrammarNormalizer.Guarded.cs),
/// takes the most steps what follows accepts; the oracle takes the fewest and leaves the rest to what follows. Where
/// the top reads the same steps after the rule (<see cref="ValuedTop"/>), the two answer one verdict at one end with the
/// text split between the rule and what follows in another place, and that, told apart from the rest by
/// <see cref="Resplit"/>, is the one disagreement the harness allows; anything else is a defect.
/// </para>
/// </remarks>
public sealed class ReentryHarnessTests
{
	// Not thread-static: a reading carried onto a stack of its own goes on on another thread, and has to find the count
	// and the clock it began with there. Each parser is read by one thread at a time. The clock leaves out the process's
	// pauses for collections, which stop the reading without being its work: beside the other test classes they last
	// seconds, and a reading that ends was told it went round.
	const string Counter = """
		static int calls;
		static long since;
		static System.TimeSpan paused;
		public static int Cap = 1000;
		public static long Ticks = System.Diagnostics.Stopwatch.Frequency / 2;
		public static void Reset() { calls = 0; since = System.Diagnostics.Stopwatch.GetTimestamp(); paused = System.GC.GetTotalPauseDuration(); }
		static void Count() { if (++calls > Cap || Spent() > Ticks) throw new System.InvalidOperationException("went round"); }
		static long Spent() { return System.Diagnostics.Stopwatch.GetTimestamp() - since - (long)((System.GC.GetTotalPauseDuration() - paused).TotalSeconds * System.Diagnostics.Stopwatch.Frequency); }
		""";

	const string Context = """
		public sealed class Ctx { public int Depth; public int Bump() { return ++Depth; } }
		static string Join(string a, string b) { return a + "|" + b; }
		static string Join(System.ReadOnlySpan<char> a, System.ReadOnlySpan<char> b) { return a.ToString() + "|" + b.ToString(); }
		static string Join(System.ReadOnlySpan<byte> a, System.ReadOnlySpan<byte> b) { return System.Text.Encoding.ASCII.GetString(a) + "|" + System.Text.Encoding.ASCII.GetString(b); }
		""";

	const string SpanHost = Counter + Context + """
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { Count(); return true; }
		static bool Dot(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == '.') { p++; return true; } return false; }
		static bool Half(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == '.') p++; return true; }
		static bool OnB(System.ReadOnlySpan<char> input, ref int p) { Count(); return p < input.Length && input[p] == 'b'; }
		""";

	const string ViewHost = Counter + Context + """
		static bool Still(ParserInput<char> input, ref int p) { Count(); return true; }
		static bool Still(ParserInput<byte> input, ref int p) { Count(); return true; }
		static bool Dot(ParserInput<char> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == '.') { p++; return true; } return false; }
		static bool Dot(ParserInput<byte> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == (byte)'.') { p++; return true; } return false; }
		static bool Half(ParserInput<char> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == '.') p++; return true; }
		static bool Half(ParserInput<byte> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == (byte)'.') p++; return true; }
		static bool OnB(ParserInput<char> input, ref int p) { Count(); return input.Peek(p, out var c) && c == 'b'; }
		static bool OnB(ParserInput<byte> input, ref int p) { Count(); return input.Peek(p, out var c) && c == (byte)'b'; }
		""";

	static readonly MethodInfo CreateMethod = typeof(EmittedCode).GetMethod("Create", BindingFlags.NonPublic | BindingFlags.Static)!;

	static bool Requested => Environment.GetEnvironmentVariable("DOTGRAM_REENTRY_HARNESS") is not null;

	static string Out => Environment.GetEnvironmentVariable("DOTGRAM_REENTRY_HARNESS_OUT") ?? Path.GetTempPath();

	/// <summary>The breaker's repros, the reviews' fixtures and the shapes the check has to be held to by name.</summary>
	static readonly string[] Named =
	[
		// A retry comes back into a rule live at the same position, and the inner entry answers with its first
		// alternative while the outer one is on its second: the parser without the check accepts.
		"T = A & 'c'\nA = 'a' | @Still & A & 'b'",
		"T = V & ';'\nV = ['0'..'9']+ | @Still & V & '%'",
		"T = Name & '='\nName = ['a'..'z']+ | @Still & Name & '\\''",
		"T = A & 'c'\nA = 'a' | @Still & B\nB = A & 'b'",

		// The reader enters a recursion the engine never enters, inside a lookahead's optional.
		"T = @OnB & A & T | ?=(('.')* & (A & T & @Dot)?) & 'a'\nA = @OnB & A & 'z'",
		"T = ?=(('.')* & (A & T & @Dot)?) & 'a'\nA = @OnB & A & 'z'",
		"T = ?=(('.')* & (A & T)?) & 'a'\nA = @OnB & A",

		// The breaker's fuzzer findings.
		// Rewritten since a recognizer that may stand is refused as the whole of a turn (GRAM4001): @Dot, which moves
		// whenever it succeeds, marked so, and (@Half)* read as @Half & ('.' & @Half)*.
		"T = @Dot:+ | B | @Dot:+ & A\nA = (@Still | 'a') & B & @Dot:+ & @Still | @OnB & T & @Still & (A)*\nB = @Half & ('.' & @Half)* & 'b' & @Half | @Half & T & T | 'b' & A & '.'",
		// And the first as found, @Dot left unmarked, its repetitions bounded at one turn, which may read nothing.
		"T = @Dot | B | @Dot & A\nA = (@Still | 'a') & B & @Dot & @Still | @OnB & T & @Still & (A)?\nB = (@Half)? & 'b' & @Half | @Half & T & T | 'b' & A & '.'",
		"T = A & ?=(?=('b')) | @Dot | @Still & T & @Dot & 'a'\nA = '.' & ?!(?!(A & @Dot & B))\nB = (@Half & A)* & @OnB & T | @OnB & B & @Dot & T",

		// Recursion first, and the base first: a cut entry fails as an alternative does.
		"T = A\nA = @Still & A & 'b' | 'a'",
		"T = A\nA = 'a' | @Still & A & 'b'",

		// Sequential entries at one position, which are not nested and do not add up.
		"T = A & A & 'c'\nA = 'a'? | @Still & A & 'b'",

		// Backtracking into an entry that returned, which puts it back among the live ones.
		"T = A & 'c' | A & 'b' & 'c'\nA = 'a' | @Still & A & 'b'",

		// A lookahead in another rule of the cycle, and in mutual recursion.
		"T = A & 'c'\nA = 'a' | @Still & C & 'b'\nC = ?='a' & A | ?!'a' & A",
		"T = A & 'c'\nA = 'a' | @Still & B\nB = ?!(A & 'c') & A & 'b' | A & 'b' & 'b'",

		// A negative lookahead left of the answer: a success it would see deeper than a bound on the entries would flip it.
		"T = A & 'c'\nA = ?!(@Still & A & 'b' & 'b') & 'a' | @Still & A & 'b'",

		// A rule calling a marked rule at the position from inside a lookahead.
		"T = ?=(A & 'b') & A & 'b' & 'c' | A & 'c'\nA = 'a' | @Still & A & 'b'",

		// A recognizer that stands at some positions only, and a rule read at a strength.
		"T = A & 'c'\nA = 'a' | @Half & A & 'b'",
		"T = E\nE = @Still & E << 2 | E & '+' & E << 1 | 'a'",
		"T = E & 'c'\nE = 'a' | @Half & E >> 1 | E & 'b' & E << 2",

		// A second entry inside a lookahead, which the bound of the input left plus one cuts: the refusal says what the
		// lookahead wanted only where the bound leaves room for it (SaysLess).
		SaysLess,

		// A prefix that gives back what the call back needs, and a choice whose first way moves where the second stands.
		"T = A & 'c'\nA = '.' & 'a' | @Dot & '.'* & A & 'b'",
		"T = A & 'c'\nA = '.' & 'a' | (@Dot | @Still) & A & 'b'",
		"T = A & 'c'\nA = '.' & 'a' | @Half & '.'* & A & 'b'",

		// Where only the first reading of the rule is kept: inside a lookahead, which answers as 0.3.0 did, and inside
		// braces or an element of a repetition marked recover, where the rule reads greedily, as its twin does (Braced);
		// a recover is compared in the readings it compiles in, and the report names the others.
		"T = ?=(A & 'b') & A & 'c'\nA = 'a' | @Still & A & 'b'",
		"T = ?=A & A & 'c'\nA = 'a' | @Half & A & 'b'",
		"T = { A } & 'b' & 'c'\nA = 'a' | @Still & A & 'b'",
		"T = { A & 'b' } & 'c'\nA = 'a' | @Still & A & 'b'",
		"T = { A } & 'c'\nA = 'a' | @Still & A & 'b'",
		"T = { U } & 'b' & 'c'\nU = A\nA = 'a' | @Still & A & 'b'",
		"T = A+ recover ';' & 'b' & 'c'\nA = 'a' | @Still & A & 'b'",
		"T = U+ recover ';' & 'c'\nU = A & 'b'?\nA = 'a' | @Still & A & 'b'",
		// Two recursive alternatives: the search is exponential in the input left, accepted or not.
		"T = A & 'c'\nA = 'a' | @Still & A & 'b' | @Still & A & 'd'",

		// The rule's text and what a loop after it reads: where the steps are split between the two.
		ValuedTop + "\nA = 'a' | @Still & A & 'b'",
		ValuedTop + "\nA = 'a' | @Half & A & 'b'",
		ValuedTop + "\nA = @Still & A & 'b' | 'a'",
		ValuedTop + "\nA = 'a' | @Still & A & 'b' | @Still & A & 'c'",
		ValuedTop + "\nA = 'a' | @Still & C & 'b'\nC = ?='a' & A | ?!'a' & A",

		// Nothing read after the call back, cut at once: by itself, mutual, moving at some positions, as the second
		// alternative, given back into by the caller, behind a lookahead, and a list with what follows it optional.
		"T = @Still & T | 'a' & T | eof",
		"T = @Still & U | 'a'\nU = @Still & T | 'b' & T",
		"T = @Half & T | eof",
		"T = 'a' & T | @Still & T | 'b'",
		"T = S & 'c'\nS = @Still & S | 'a' | 'a' & 'b'",
		"T = ?!'b' & @Still & T | 'a' & T | 'b'",
		"T = S & eof\nS = @Still & S | 'a' & ('+' & S)?",

		// Something read after the call back on every way round, the rule read as it is written: its entries at one
		// position counted, one deeper than the input left plus one failed. Either order, a value the cycle builds read by
		// a guard, parameters, a context, a binding and a count, a recognizer that stands at some positions only, the rule
		// called twice at one position, and through another rule.
		"T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)",
		"T = A & 'c'\nA = @Still & A & 'b' & when @(true) | 'a'",
		"T = d: A & when @(d >= 2) & 'c'\nA : @int = 'a' => @(1) | @Still & i: A & 'b' => @(i + 1)",
		"T = P('a', 'b') & 'c'\nP(x, y) = @Still & P(y, x) & x | y",
		"context : @Ctx\nT = A & 'c'\nA = 'a' | @Still & A & 'b'",
		"T = A & 'c'\nA = 'a' | @Still & A & $q: 'b' & ('.'){#q}",
		"T = A & 'c'\nA = 'a' | @Half & A & 'b' & when @(true)",
		"T = A & 'b' & 'c' | A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)",
		"T = A & 'c'\nA = 'a' | @Still & B & when @(true)\nB = A & 'b'",
	];

	/// <summary>
	/// A grammar whose refusals the count makes say less — the same verdict at the same place, without what a lookahead
	/// the count cut would have wanted.
	/// </summary>
	const string SaysLess = "T = R & 'c'\nR = @Still | @Still & ?=R & 'x'";

	/// <summary>
	/// Grammars the count answers otherwise than the parser without it, each with why: what reads on the cycle is not only
	/// the text and the position. They are counted all the same — every parse ends — and a reading that needed the rule
	/// entered at one position more often than the input left plus one is refused.
	/// </summary>
	static readonly (string Grammar, string Why)[] Known =
	[
		(
			"T = d: A & when @(d >= 4)\nA : @int = 'a' => @(1) | @Still & i: A => @(i + 1)",
			"a guard reads a value the cycle builds, which grows with the depth while the span stays the same"
		),
		(
			"context : @Ctx\nT = A\nA = when @(context.Depth >= 5) & 'x' | when @(context.Bump() > 0) & @Still & A",
			"a guard reads the context a construction on the cycle writes, which changes between entries at one position"
		),
		(
			"context : @Ctx\nT = A & eof\nA = @Still & when @(context.Bump() < 10) & A & 'b' | when @(context.Depth >= 5) & 'a'",
			"something is read after the call back, but a hook on the cycle writes the context a later reading reads: a count of the entries would cut away what they wrote"
		),
		(
			"context : @Ctx\nT = A & 'x' | when @(context.Depth >= 5) & 'a'\nA = 'a' | @Still & when @(context.Bump() < 10) & A & 'b'",
			"the same with the base first, the context read by the caller's other alternative after the rule gave up"
		),
	];

	/// <summary>The shapes the enumeration is made of: each with <c>{R}</c> a recognizer, <c>{B}</c> a base, <c>{S}</c> a segment.</summary>
	static readonly string[] Shapes =
	[
		"A = {B} | {R} & A & {S}",
		"A = {R} & A & {S} | {B}",
		"A = {B} | {R} & A & {S} | {R} & A & 'c'",
		"A = {R} & A & {S} | {B} | {R} & A & 'c'",
		"A = {B} | 'c'? & {R} & A & {S}",
		"A = {B} | {R} & 'c'? & A & {S}",
		"A = {B} | {R} & C\nC = A & {S}",
		"A = {B} | ({R} & A & {S})+",
		"A = {B} | ?=({R} & A) & 'b' & {S}",
		"A = ?!({R} & A & 'b' & 'b') & {B} | {R} & A & {S}",
		"A = {B} | {R} & C & {S}\nC = ?='a' & A | ?!'a' & A",
		"A = {B} | {R} & C\nC = ?!(A & 'c') & A & {S} | A & 'b' & 'b'",

		// A prefix read in more than one way, some moving and some standing at one position: a run after the
		// recognizer that gives back what a base needs, a choice whose first way moves and whose second stands, the
		// other way round, and an optional.
		"A = '.' & {B} | {R} & '.'* & A & {S}",
		"A = {B} | (@Dot | {R}) & A & {S}",
		"A = {B} | ({R} | @Dot) & A & {S}",
		"A = '.' & {B} | {R} & '.'? & A & {S}",

		// Nothing read after the call back.
		"A = {B} & {S} | {R} & A",
		"A = {R} & A | {B} & {S}",
		"A = {B} | {R} & C\nC = {S} & A | A",
		"A = {B} & ({S} & A)? | {R} & A",
	];

	/// <summary>Whether the wide grid is asked for (<c>DOTGRAM_REENTRY_HARNESS_WIDE=1</c>): segments that read a run, more recognizers, more callers.</summary>
	static bool Wide => Environment.GetEnvironmentVariable("DOTGRAM_REENTRY_HARNESS_WIDE") is not null;

	static string[] Recognizers => Wide ? ["@Still", "@Half", "@OnB"] : ["@Still", "@Half"];

	static readonly string[] Bases = ["'a'", "'a'+"];

	static string[] Segments => Wide ? ["'b'", "'b'?", "('b')*", "'b' & 'b'?"] : ["'b'", "'b'?"];

	/// <summary>
	/// A top that reads the steps again after the rule and answers how the text was split between the two: the rule's
	/// text, a bar, and what the loop after it read.
	/// </summary>
	const string ValuedTop = "T : @string = r: A & t: ('b')* & eof => @(Join(r, t))";

	static string[] Tops => Wide ? ["T = A", "T = A & 'c'", "T = A & A & 'c'", ValuedTop] : ["T = A & 'c'", "T = A & A & 'c'", ValuedTop];

	static IEnumerable<string> Enumerated()
	{
		foreach (var shape in Shapes)
			foreach (var recognizer in Recognizers)
				foreach (var basis in Bases)
					foreach (var segment in Segments)
						foreach (var top in Tops)
							yield return top + "\n" + shape.Replace("{R}", recognizer).Replace("{B}", basis).Replace("{S}", segment);
	}

	/// <summary>One parser, compiled into a context of its own so that thousands of them come and go.</summary>
	/// <param name="Source">What the generator wrote, every file of it.</param>
	sealed record Built(Assembly Assembly, bool Marked, string Source);

	/// <summary>Why the last <see cref="Build"/> on this thread compiled nothing: its first error.</summary>
	[ThreadStatic]
	static string? _refusal;

	static Built? Build(string grammar, bool direct, bool tape, bool buffered, bool unchecked_, bool lexical = false, bool chainTest = true)
	{
		GramCompilation result;
		var was   = Reentry.Unchecked;
		var chain = Reentry.ChainTestDisabledForTesting;

		try
		{
			Reentry.Unchecked = unchecked_;

			if (!chainTest)
				Reentry.ChainTestDisabledForTesting = true;

			result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = direct,
				Lexical        = lexical,
				Carrier        = tape ? CarrierKind.Deferred : CarrierKind.Auto,
				BufferedInput  = buffered,
				BufferedBytes  = buffered,
				SymbolResolver = buffered ? StandingTurnTests.ViewResolver.Instance : PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});
		}
		finally
		{
			Reentry.Unchecked                   = was;
			Reentry.ChainTestDisabledForTesting = chain;
		}

		if (result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error) || result.Sources.Count == 0)
		{
			_refusal = result.Diagnostics.FirstOrDefault(static one => one.Severity == GramSeverity.Error) is { } error
				? $"{error.Id} {error.Message}"
				: "no source";

			return null;
		}

		var compilation = (CSharpCompilation)CreateMethod.Invoke(null,
		[
			// A grammar with no recognizer of the host, a twin, has no input view to declare one over.
			result.Sources[0].Text, "Probe", null, buffered ? (grammar.Contains('@') ? ViewHost : Counter + Context) : SpanHost,
			result.Sources.Skip(1).Select(static one => one.Text).ToArray(), null, false,
		])!;

		using var stream = new MemoryStream();

		var emitted = compilation.Emit(stream);

		if (!emitted.Success)
			throw new InvalidOperationException(
				"C# failed:\n" + string.Join("\n", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(5)) + "\n" + grammar);

		stream.Position = 0;

		return new Built(
			Assembly.Load(stream.ToArray()),
			result.Diagnostics.Any(static one => one.Id == Reentry.Reenters),
			string.Join("\n", result.Sources.Select(static one => one.Text)));
	}

	/// <summary>The verdict, where it stopped and what it said; <c>LOOP</c> where the recognizers went past the cap.</summary>
	static string Answer(Assembly parser, string input, Type over)
	{
		var type = parser.GetType("Probe")!;

		type.GetMethod("Reset")!.Invoke(null, null);

		// A grammar with a context is handed a fresh one, after the input.
		var context = type.GetNestedType("Ctx");
		var method  = type.GetMethods().FirstOrDefault(one =>
			one.Name == "TryParseT" && one.ReturnType != typeof(bool) &&
			one.GetParameters().Select(static parameter => parameter.ParameterType).SequenceEqual(
				(over == typeof(string) ? new[] { typeof(string) } : [over]).Concat(
					one.GetParameters().Any(parameter => parameter.ParameterType == context) ? [context!] : []).Concat(
					over == typeof(string) ? [] : [typeof(int?), typeof(int?)])));

		if (method is null)
			return "none";

		object match;

		var text = over == typeof(string) ? input : over == typeof(Stream) ? new MemoryStream(Encoding.ASCII.GetBytes(input)) : (object)new StringReader(input);
		var args = new List<object?> { text };

		if (method.GetParameters().Any(parameter => parameter.ParameterType == context))
			args.Add(Activator.CreateInstance(context!));

		if (over != typeof(string))
		{
			args.Add(1);
			args.Add(1 << 16);
		}

		try
		{
			match = method.Invoke(null, [.. args])!;
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is { } inner)
		{
			return inner.Message == "went round" || inner is InsufficientExecutionStackException ? "LOOP" : "EXC " + inner.GetType().Name + ": " + inner.Message;
		}

		object? Read(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (bool)Read("IsSuccess")!
			? $"ok@{(long)Read("Position")! + (int)Read("Length")!} {(Read("Value") is byte[] bytes ? Encoding.ASCII.GetString(bytes) : Read("Value"))}"
			: $"no@{Read("Position")} {Read("Outcome")} {Read("Error")}";
	}

	/// <summary>
	/// Whether a grammar reads its rule where only the first reading of what is read is kept — inside braces, in an
	/// element of a repetition marked recover: there the rule reads as its twin, greedily, where 0.3.0 read the base
	/// first, and the twin is what it is held to.
	/// </summary>
	static bool Braced(string grammar)
	{
		return grammar.Contains("{ ", StringComparison.Ordinal) || grammar.Contains(" recover ", StringComparison.Ordinal);
	}

	/// <summary>
	/// The verdict and where it ended, without what a refusal expected: the twin names what it expected by rules the
	/// rule past the recognizer reads through others.
	/// </summary>
	static string Ended(string answer)
	{
		return answer.StartsWith("no@", StringComparison.Ordinal) && answer.IndexOf(' ', StringComparison.Ordinal) is > 0 and var space
			? answer[..space]
			: answer;
	}

	/// <summary>The grammar without the recognizer that always stands: the twin of the rule past it.</summary>
	static string Twin(string grammar)
	{
		return grammar.Replace("@Still & ", "", StringComparison.Ordinal);
	}

	static IEnumerable<string> Inputs(string alphabet, int longest)
	{
		var all  = new List<string> { "" };
		var last = new List<string> { "" };

		for (var length = 1; length <= longest; length++)
		{
			last = [.. last.SelectMany(prefix => alphabet.Select(c => prefix + c))];
			all.AddRange(last);
		}

		return all;
	}

	/// <summary>The characters a grammar's literals name, and the dot its recognizers move over.</summary>
	static string Alphabet(string grammar)
	{
		var letters = new SortedSet<char>();

		for (var at = 0; at + 2 < grammar.Length; at++)
			if (grammar[at] == '\'' && grammar[at + 2] == '\'' && grammar[at + 1] != '\\')
				letters.Add(grammar[at + 1]);

		if (grammar.Contains("..", StringComparison.Ordinal))
			letters.Add('1');

		letters.Add('.');
		letters.Add('b');

		return string.Concat(letters);
	}

	/// <summary>What one grammar answered, form by form and input by input, against its oracle.</summary>
	sealed class Tally
	{
		public int Grammars;

		/// <summary>The grammars whose counted cycle is no chain, refused by the build and compared with the chain test taken away.</summary>
		public int Refused;
		public int Marked;
		public long Equal;
		public long Ended;
		public long Differ;
		public long Loops;
		public long Slow;
		public long Same;
		public long Resplit;
		public int Twinned;
		public readonly ConcurrentQueue<string> Uncompiled = new();
		public int Valued;
		public readonly ConcurrentQueue<string> Problems = new();
	}

	static void Compare(string grammar, int longest, int longestStreamed, Tally tally)
	{
		// A counted cycle that is no chain is refused by the build: its count is held to the oracle all the same, with the
		// chain test taken away.
		var unchained = Unchained(grammar, tally.Problems);
		var was       = Reentry.ChainTestDisabledForTesting;

		if (unchained)
			System.Threading.Interlocked.Increment(ref tally.Refused);

		try
		{
			Reentry.ChainTestDisabledForTesting = unchained;

			Compared(grammar, longest, longestStreamed, tally);
		}
		finally
		{
			Reentry.ChainTestDisabledForTesting = was;
		}
	}

	/// <summary>
	/// Whether the build refuses a grammar as one whose counted cycle is no chain: a GRAM5021 error, and only where the
	/// grammar has a counted rule; anything else wrong is a problem.
	/// </summary>
	static bool Unchained(string grammar, ConcurrentQueue<string> problems)
	{
		var result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
		{
			ClassName      = "Probe",
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		var refused = result.Diagnostics.Any(static one => one.Id == Reentry.Reenters && one.Severity == GramSeverity.Error);

		if (refused)
		{
			var graph = GrammarNormalizer.Normalize(GrammarBinder.Bind(GramParser.Parse(GramLexer.Tokenize(grammar + "\nparse T", RoslynCSharpScanner.Instance)).File));

			if (!graph.Rules.Any(rule => Reentry.Bounded(graph, rule)))
				problems.Enqueue($"refused as no chain without a counted rule\n{grammar}");
		}

		return refused;
	}

	static void Compared(string grammar, int longest, int longestStreamed, Tally tally)
	{
		var alphabet = Alphabet(grammar);

		// As long as keeps a few hundred inputs a form: a wide alphabet is read shorter.
		while (longest > 2 && Math.Pow(alphabet.Length, longest) > 400)
			longest--;

		var strings  = Inputs(alphabet, longest).ToArray();
		var streamed = strings.Where(one => one.Length <= longestStreamed).ToArray();
		var marked   = false;
		var compiled = false;

		foreach (var direct in new[] { true, false })
			foreach (var tape in new[] { false, true })
				foreach (var buffered in new[] { false, true })
				{
					var checkedOne = Build(grammar, direct, tape, buffered, unchecked_: false);
					// Inside braces the rule reads as its twin, greedily, and 0.3.0 read the base first: the twin is the oracle.
					var oracle     = Build(Braced(grammar) ? Twin(grammar) : grammar, direct, tape, buffered, unchecked_: true);

					// A grammar read where only the first reading is kept may not compile in every reading — a recover is
					// not carried by every one: it is compared in those it compiles in, and the rest are told.
					if (checkedOne is null || oracle is null)
					{
						if (!Braced(grammar))
							return;

						tally.Uncompiled.Enqueue($"{(direct ? "direct" : "engine")}{(tape ? "/tape" : "/imm")}{(buffered ? "/view" : "/span")}: {_refusal}\n{grammar}");

						continue;
					}

					compiled = true;

					// The checked parser is let read far longer than the oracle: going round is the oracle's, and a
					// search that is long but ends is told from one that does not.
					checkedOne.Assembly.GetType("Probe")!.GetField("Cap")!.SetValue(null, int.Parse(Environment.GetEnvironmentVariable("DOTGRAM_REENTRY_HARNESS_CAP") ?? "30000"));
					checkedOne.Assembly.GetType("Probe")!.GetField("Ticks")!.SetValue(null, System.Diagnostics.Stopwatch.Frequency * 10);

					marked |= checkedOne.Marked;

					var reading = (direct ? "direct" : "engine") + (tape ? "/tape" : "/imm") + (buffered ? "/view" : "/span");

					// A cycle the check does not cut is the parser without it, character for character: nothing to read.
					if (checkedOne.Source == oracle.Source)
					{
						System.Threading.Interlocked.Increment(ref tally.Same);

						continue;
					}

					foreach (var form in buffered ? new[] { typeof(string), typeof(TextReader), typeof(Stream) } : [typeof(string)])
						foreach (var input in form == typeof(string) ? strings : streamed)
						{
							var expected = Answer(oracle.Assembly, input, form);
							var got      = Answer(checkedOne.Assembly, input, form);

							if (expected == "none")
								continue;

							if (expected == "LOOP")
							{
								System.Threading.Interlocked.Increment(ref tally.Loops);

								// Past the checked parser's own, far larger cap: a search that ends, but not soon, where the
								// oracle never does — told apart, and not a disagreement.
								if (got == "LOOP")
								{
									System.Threading.Interlocked.Increment(ref tally.Slow);
									tally.Problems.Enqueue($"SLOW {reading}/{form.Name} \"{input}\": the oracle goes round, the checked parser reads past its cap\n{grammar}");
								}
								else if (got.StartsWith("EXC", StringComparison.Ordinal))
								{
									System.Threading.Interlocked.Increment(ref tally.Differ);
									tally.Problems.Enqueue($"{reading}/{form.Name} \"{input}\": the oracle goes round, the checked parser gives {got}\n{grammar}");
								}
								else
									System.Threading.Interlocked.Increment(ref tally.Ended);
							}
							else if (expected == got || (Braced(grammar) || grammar == SaysLess) && Ended(expected) == Ended(got))
								System.Threading.Interlocked.Increment(ref tally.Equal);
							else if (grammar.StartsWith("T : @string", StringComparison.Ordinal) && Resplit(expected, got))
								System.Threading.Interlocked.Increment(ref tally.Resplit);
							else
							{
								System.Threading.Interlocked.Increment(ref tally.Differ);
								tally.Problems.Enqueue($"{reading}/{form.Name} \"{input}\": the oracle {expected} | the checked parser {got}\n{grammar}");
							}
						}
				}

		if (!compiled && Braced(grammar))
			return;

		System.Threading.Interlocked.Increment(ref tally.Grammars);

		if (Braced(grammar))
			System.Threading.Interlocked.Increment(ref tally.Twinned);

		if (grammar.StartsWith("T : @string", StringComparison.Ordinal))
			System.Threading.Interlocked.Increment(ref tally.Valued);

		if (marked)
			System.Threading.Interlocked.Increment(ref tally.Marked);
	}

	/// <summary>
	/// Whether two answers of a <see cref="ValuedTop"/> are one verdict at one end with the text split elsewhere: both
	/// accepted, at the same place, the rule's text and what the loop read making the same text, the rule's text no
	/// shorter where the rule reads as the left recursion it is, which takes the most steps.
	/// </summary>
	static bool Resplit(string oracle, string checkedOne)
	{
		if (!oracle.StartsWith("ok@", StringComparison.Ordinal) || !checkedOne.StartsWith("ok@", StringComparison.Ordinal))
			return false;

		var (end, split) = Cut(oracle);
		var (now, again) = Cut(checkedOne);

		return end == now && split is { } one && again is { } other && one.Whole == other.Whole && one.Rule.Length <= other.Rule.Length;

		static (string End, (string Rule, string Whole)? Split) Cut(string answer)
		{
			var space = answer.IndexOf(' ', StringComparison.Ordinal);
			var value = answer[(space + 1)..];
			var bar   = value.LastIndexOf('|');

			return bar < 0 ? (answer[..space], null) : (answer[..space], (value[..bar], value[..bar] + value[(bar + 1)..]));
		}
	}

	static Tally Run(IEnumerable<string> grammars, int longest, int longestStreamed, string report)
	{
		var tally   = new Tally();
		var pending = new ConcurrentQueue<string>(grammars);
		var thrown  = new ConcurrentQueue<Exception>();

		// Threads of their own, with stacks deep enough that an oracle going round reaches the cap before the
		// stack's margin: an exception thrown there, near the end of a stack, would take the process with it.
		var workers = Enumerable.Range(0, Math.Max(1, Environment.ProcessorCount / 3)).Select(_ => new System.Threading.Thread(() =>
		{
			while (pending.TryDequeue(out var grammar))
			{
				try
				{
					var watch = System.Diagnostics.Stopwatch.StartNew();

					Compare(grammar, longest, longestStreamed, tally);

					lock (pending)
						File.AppendAllText(Path.Combine(Out, report + ".progress"), $"{watch.ElapsedMilliseconds} ms {grammar.Replace("\n", " ;; ")}\n");
				}
				catch (Exception caught)
				{
					thrown.Enqueue(new InvalidOperationException(grammar, caught));
				}
			}
		}, 256 << 20)).ToList();

		foreach (var worker in workers)
			worker.Start();

		foreach (var worker in workers)
			worker.Join();

		foreach (var one in thrown)
			tally.Problems.Enqueue("THREW " + one.InnerException!.GetType().Name + ": " + string.Join(" | ", one.InnerException.Message.Split('\n').Take(4)) + "\n" + one.Message);

		var problems = tally.Problems.ToArray();

		File.WriteAllText(
			Path.Combine(Out, report),
			$"grammars {tally.Grammars}, marked {tally.Marked}, refused as no chain {tally.Refused}; readings generated as without the check {tally.Same}; " +
			$"answers equal {tally.Equal}, same verdict and end with the steps split elsewhere {tally.Resplit} (of {tally.Valued} grammars with a top that shows it), oracle went round {tally.Loops} " +
			$"(checked ended {tally.Ended}, checked past its cap {tally.Slow}); differing {tally.Differ}; " +
			$"{tally.Twinned} grammars read the rule where only its first reading is kept and are held to its twin, not to 0.3.0; " +
			$"readings such a grammar does not compile in: {tally.Uncompiled.Count}\n\n" +
			string.Join("\n\n", tally.Uncompiled.Select(static one => "NOT COMPILED " + one)) + (tally.Uncompiled.IsEmpty ? "" : "\n\n") +
			string.Join("\n\n", problems));

		return tally;
	}

	/// <summary>
	/// A cycle cut at once, or one whose entries at a position are counted, read from a position, in a window and searched
	/// for, answers as without the check wherever that one ends, and ends where it goes round.
	/// </summary>
	[Theory]
	[InlineData(true, "T = A & 'c'\nA = 'a' & A | @Still & A | 'b'")]
	[InlineData(false, "T = A & 'c'\nA = 'a' & A | @Still & A | 'b'")]
	[InlineData(true, "T = A & 'c'\nA = @Half & A | 'a' & A | 'b'")]
	[InlineData(false, "T = A & 'c'\nA = @Half & A | 'a' & A | 'b'")]
	[InlineData(true, "T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)")]
	[InlineData(false, "T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)")]
	[InlineData(true, "T = A & 'c'\nA = @Still & A & 'b' & when @(true) | 'a'")]
	[InlineData(false, "T = A & 'c'\nA = @Still & A & 'b' & when @(true) | 'a'")]
	public void A_cut_reads_from_a_position_and_in_a_search_as_without_the_check(bool direct, string grammar)
	{
		var oracle     = BuildPublished(grammar + "\npositional parse T\nfind T", direct, unchecked_: true);
		var checkedOne = Patient(BuildPublished(grammar + "\npositional parse T\nfind T", direct, unchecked_: false));

		foreach (var input in new[] { "xabc", "abcabbc", "xabbbcy", "abc;abbc" })
		{
			Agrees(Found(oracle, input), Found(checkedOne, input));

			for (var at = 0; at < input.Length; at++)
			{
				Agrees(From(oracle, input, at, null), From(checkedOne, input, at, null));

				for (var length = 0; at + length <= input.Length; length++)
					Agrees(From(oracle, input, at, length), From(checkedOne, input, at, length));
			}
		}
	}

	/// <summary>
	/// The shapes held to the reference: a rule read as it is written (a guard on the way keeps it so), with a call back
	/// that something reads after — once or in a way that may read nothing — or that a lookahead sees, a base that may
	/// read nothing, a binding, the rule reached through another, a hook that writes the context on the way, calls back
	/// inside braces and under a negative lookahead, nothing read after the call back, and a top that calls it twice at one
	/// position.
	/// </summary>
	static readonly string[] Written =
	[
		"A = {B} | {R} & A & {S} & when @(true)",
		"A = {R} & A & {S} & when @(true) | {B}",
		"A = {B} | {R} & A & {S} & when @(true) | {R} & A & 'c'",
		"A = {B} | {R} & C & when @(true)\nC = A & {S}",
		"A = {B} | {R} & A & $q: ({S}) & when @(true)",
		"A = {B} | ?=({R} & A) & 'b' & {S} & when @(true)",
		"A = {B} | {R} & when @(context.Bump() > 0) & A & {S}",
		"A = {B} | { {R} & A } & {S} & when @(true)",
		"A = {B} | {R} & { A & {S} } & when @(true)",
		"A = ?!({R} & A & 'b' & 'b') & {B} & when @(true) | {R} & A & {S} & when @(true)",
		"A = {B} | {R} & ?!(A & 'c') & A & {S} & when @(true)",
		"A = {B} & when @(true) | {R} & A",
	];

	/// <summary>The grammars of <see cref="Written"/>: a short grid on every run, the whole one where the harness is asked for.</summary>
	static IEnumerable<string> WrittenGrammars(bool whole)
	{
		string[] recognizers = whole ? ["@Still", "@Half", "@OnB"] : ["@Still"];
		string[] bases       = whole ? ["'a'", "'a'+", "'a'?"] : ["'a'"];
		string[] segments    = whole ? ["'b'", "'b'?", "'b' & 'b'?", "('b')*"] : ["'b'", "'b'?"];
		string[] tops        = whole ? ["T = A & 'c'", "T = A & 'b' & 'c' | A & 'c'", "T = A"] : ["T = A & 'c'", "T = A & 'b' & 'c' | A & 'c'"];

		foreach (var shape in Written)
			foreach (var recognizer in recognizers)
				foreach (var basis in bases)
					foreach (var segment in segments)
						foreach (var top in tops)
							yield return (shape.Contains("context", StringComparison.Ordinal) ? "context : @Ctx\n" : "") + top + "\n" + shape.Replace("{R}", recognizer).Replace("{B}", basis).Replace("{S}", segment);
	}

	/// <summary>
	/// Two layers, input by input up to four items over each grammar's alphabet (three on an ordinary run), by methods and in the engine: the
	/// generated parser answers what the reference answers with the same check — every rule that comes back to itself
	/// where it stands checked as the generated one checks it — wherever that reference ends; and that reference answers
	/// what the reference without any check answers wherever the latter ends. Where the checked reference passes its budget,
	/// nothing is compared; where a hook names the context, the parser is held to being counted. A grammar compiles exactly
	/// where its counted cycle is a chain: one the build refuses has a counted rule, and is held to the reference with the
	/// chain test taken away.
	/// </summary>
	[Fact]
	public void The_count_agrees_with_the_reference_with_it_and_without()
	{
		var (grammars, bounded, refused, ended, rounds, failures) = (0, 0, 0, 0, 0, new ConcurrentQueue<string>());

		var pending = new ConcurrentQueue<string>(WrittenGrammars(Requested));

		// Threads of their own, with stacks deep enough for the reference's search, a few at a time.
		var workers = Enumerable.Range(0, Math.Max(1, Environment.ProcessorCount / 3)).Select(_ => new System.Threading.Thread(() =>
		{
			while (pending.TryDequeue(out var grammar))
			{
				try
				{
					var unchained = Unchained(grammar, failures);
					var was       = Reentry.ChainTestDisabledForTesting;

					(bool Bounded, int Ended, int Rounds) counted;

					try
					{
						Reentry.ChainTestDisabledForTesting = unchained;

						counted = Referenced(grammar, failures);
					}
					finally
					{
						Reentry.ChainTestDisabledForTesting = was;
					}

					var (one, ends, round) = counted;

					System.Threading.Interlocked.Increment(ref grammars);
					System.Threading.Interlocked.Add(ref bounded, one ? 1 : 0);
					System.Threading.Interlocked.Add(ref refused, unchained ? 1 : 0);
					System.Threading.Interlocked.Add(ref ended, ends);
					System.Threading.Interlocked.Add(ref rounds, round);
				}
				catch (Exception thrown)
				{
					failures.Enqueue($"threw {thrown.GetType().Name}: {thrown.Message}\n{grammar}");
				}
			}
		}, 256 << 20)).ToList();

		foreach (var worker in workers)
			worker.Start();

		foreach (var worker in workers)
			worker.Join();

		Assert.True(failures.IsEmpty, string.Join("\n\n", failures.Take(10)));
		Assert.True(bounded > refused && refused > 0 && ended > 0, $"{grammars} grammars, {bounded} with a bounded rule, {refused} refused as no chain, {ended} inputs the count ends");

		TestContext.Current.SendDiagnosticMessage($"{grammars} grammars, {bounded} with a bounded rule, {refused} of them refused as no chain; {ended} inputs the reference without the check goes round on and the count ends; {rounds} that go round either way");
	}

	/// <summary>
	/// One grammar of <see cref="The_count_agrees_with_the_reference_with_it_and_without"/>: whether it has a bounded
	/// rule, on how many inputs the count ends what goes round without it, and on how many both go round.
	/// </summary>
	static (bool Bounded, int Ended, int Rounds) Referenced(string grammar, ConcurrentQueue<string> failures)
	{
		// A hook that names the context has no reference semantics: such a rule is held to being counted only.
		if (grammar.Contains("context", StringComparison.Ordinal))
		{
			foreach (var direct in new[] { true, false })
			{
				var built = Build(grammar, direct, tape: false, buffered: false, unchecked_: false);

				if (built is null)
				{
					failures.Enqueue($"not compiled: {_refusal}\n{grammar}");

					break;
				}

				if (!built.Source.Contains("reentries", StringComparison.Ordinal))
					failures.Enqueue($"{(direct ? "direct" : "engine")}: a cycle with a hook on the context is not counted\n{grammar}");
			}

			return (false, 0, 0);
		}

		var graph = GrammarNormalizer.Normalize(GrammarBinder.Bind(GramParser.Parse(GramLexer.Tokenize(grammar + "\nparse T", RoslynCSharpScanner.Instance)).File));
		var start = graph.Rules.First(static rule => rule.Name == "T");

		var (ended, rounds) = (0, 0);

		// The reference answers once an input, with the check and without; each parser is held to both.
		var inputs     = Inputs(Alphabet(grammar), Requested ? 4 : 3).ToArray();
		var references = inputs.Select(input => (Checks: Reference(graph, start, input, checks: true), Without: Reference(graph, start, input, checks: false))).ToArray();

		for (var at = 0; at < inputs.Length; at++)
		{
			var (checks, without) = references[at];

			if (without == "LOOP")
			{
				if (checks != "LOOP")
					ended++;
				else
					rounds++;
			}
			else if (checks != without)
				failures.Enqueue($"\"{inputs[at]}\": reference with the check {checks} | without {without}\n{grammar}");
		}

		foreach (var direct in new[] { true, false })
		{
			var built = Build(grammar, direct, tape: false, buffered: false, unchecked_: false);

			if (built is null)
			{
				failures.Enqueue($"not compiled: {_refusal}\n{grammar}");

				break;
			}

			for (var at = 0; at < inputs.Length; at++)
			{
				var checks = references[at].Checks;

				if (checks == "LOOP")
					continue;

				var got       = Answer(Patient(built.Assembly), inputs[at], typeof(string));
				var generated = got.StartsWith("ok@", StringComparison.Ordinal) ? "ok" : got.StartsWith("no@", StringComparison.Ordinal) ? "no" : got;

				if (generated != checks)
					failures.Enqueue($"{(direct ? "direct" : "engine")} \"{inputs[at]}\": generated {got} | reference with the check {checks}\n{grammar}");
			}
		}

		return (graph.Rules.Any(rule => Reentry.Bounded(graph, rule)), ended, rounds);
	}

	/// <summary>What the reference answers, <c>LOOP</c> where it read past its budget of steps.</summary>
	static string Reference(RecognitionGraph graph, RuleSymbol start, string input, bool checks)
	{
		var setting = new ReferenceInterpreter.Setting(Host, checks, 3000);

		try
		{
			return ReferenceInterpreter.Parses(graph, start, input, setting) ? "ok" : "no";
		}
		catch (ReferenceInterpreter.WentRound)
		{
			return "LOOP";
		}
	}

	/// <summary>The recognizers of <see cref="SpanHost"/>, for the reference: where each ends, or -1 where it refuses.</summary>
	static int Host(string name, string text, int at)
	{
		var dot = at < text.Length && text[at] == '.';

		return name switch
		{
			"Still" => at,
			"Half"  => dot ? at + 1 : at,
			"Dot"   => dot ? at + 1 : -1,
			"OnB"   => at < text.Length && text[at] == 'b' ? at : -1,
			_       => throw new ArgumentException(name, nameof(name)),
		};
	}

	/// <summary>
	/// A counted rule refuses a run forty thousand characters long by methods, where each entry deepens the reading and
	/// it is carried onto stacks of its own: the refusal, not an exception and not a reading that never ends.
	/// </summary>
	[Fact]
	public void A_deep_refusal_is_carried_across_stacks_and_ends()
	{
		var built  = Build("T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)", direct: true, tape: false, buffered: false, unchecked_: false)!;
		var parser = built.Assembly.GetType("Probe")!;

		parser.GetField("Cap")!.SetValue(null, int.MaxValue);
		// Far above the dozen seconds it takes alone: a full run beside others has taken seven times that.
		parser.GetField("Ticks")!.SetValue(null, System.Diagnostics.Stopwatch.Frequency * 600);

		Assert.StartsWith("no@0 NoMatch", Answer(built.Assembly, new string('b', 40_000), typeof(string)), StringComparison.Ordinal);
	}

	/// <summary>
	/// A parser that ends let read as long as the harness lets the checked one read, by calls and by the clock: the half
	/// second an oracle is given to show it goes round is less than a first reading takes on a loaded machine.
	/// </summary>
	static Assembly Patient(Assembly parser)
	{
		var type = parser.GetType("Probe")!;

		type.GetField("Cap")!.SetValue(null, 30000);
		type.GetField("Ticks")!.SetValue(null, System.Diagnostics.Stopwatch.Frequency * 10);

		return parser;
	}

	/// <summary>The same answer where the oracle gives one; an end where it goes round.</summary>
	static void Agrees(string oracle, string checkedOne)
	{
		if (oracle.Contains("LOOP", StringComparison.Ordinal))
			Assert.DoesNotContain("LOOP", checkedOne, StringComparison.Ordinal);
		else
			Assert.Equal(oracle, checkedOne);
	}

	static Assembly BuildPublished(string grammar, bool direct, bool unchecked_)
	{
		var was = Reentry.Unchecked;

		try
		{
			Reentry.Unchecked = unchecked_;

			var result = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = direct,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});

			EmittedCode.Quiet(result.Diagnostics);

			return EmittedCode.Compile(
				result.Sources[0].Text, className: "Probe", declarationMembers: SpanHost,
				sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		}
		finally
		{
			Reentry.Unchecked = was;
		}
	}

	static string Found(Assembly parser, string input)
	{
		parser.GetType("Probe")!.GetMethod("Reset")!.Invoke(null, null);

		var found = new List<string>();

		try
		{
			foreach (var match in (System.Collections.IEnumerable)parser.GetType("Probe")!.GetMethod("FindT", [typeof(string)])!.Invoke(null, [input])!)
				found.Add(match.GetType().GetProperty("Position")!.GetValue(match) + "+" + match.GetType().GetProperty("Length")!.GetValue(match));
		}
		catch (InvalidOperationException thrown) when (thrown.Message == "went round")
		{
			found.Add("LOOP");
		}

		return string.Join(" ", found);
	}

	static string From(Assembly parser, string input, int at, int? length)
	{
		var type = parser.GetType("Probe")!;

		type.GetMethod("Reset")!.Invoke(null, null);

		var method = length is null
			? type.GetMethod("TryParseT", [typeof(string), typeof(int)])!
			: type.GetMethod("TryParseT", [typeof(string), typeof(int), typeof(int)])!;

		try
		{
			var match = method.Invoke(null, length is null ? [input, at] : [input, at, length.Value])!;

			object? Read(string name)
			{
				return match.GetType().GetProperty(name)!.GetValue(match);
			}

			return (bool)Read("IsSuccess")! ? $"ok@{Read("Position")}+{Read("Length")}" : $"no@{Read("Position")} {Read("Outcome")} {Read("Error")}";
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException?.Message == "went round")
		{
			return "LOOP";
		}
	}

	/// <summary>
	/// A grammar cut in two whose tokenizer reads a rule that comes back to itself compiles, and reads as without the check;
	/// one whose counted cycle is no chain (a call back inside a repetition) is refused, and reads so with the chain test
	/// taken away.
	/// </summary>
	[Theory]
	[InlineData("Rest   = @Dot & Rest & 'b' | \"*)\"", "ab (*.*)b", true)]
	[InlineData("Rest   = ([^ '*'] | @Dot & Rest)* & \"*)\"", "ab (**)", false)]
	[InlineData("Rest   = @Dot & Rest | [^ '*'] & Rest | \"*)\"", "ab (*.x.*)", true)]
	public void A_tokenizer_rule_that_comes_back_compiles(string rest, string input, bool chain)
	{
		var grammar = "using Lexical;\ntrivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName   = ['a'..'z']+\n\tRemark = \"(*\" & Rest\n\t" + rest + "\n}\nT = Name & Remark";

		foreach (var direct in new[] { true, false })
		{
			Assert.Equal(chain, Build(grammar, direct, tape: false, buffered: false, unchecked_: false, lexical: true) is not null);

			var oracle     = Build(grammar, direct, tape: false, buffered: false, unchecked_: true, lexical: true)!;
			var checkedOne = Build(grammar, direct, tape: false, buffered: false, unchecked_: false, lexical: true, chainTest: chain)!;

			Assert.True(checkedOne.Marked);
			Assert.StartsWith("ok@", Answer(Patient(oracle.Assembly), input, typeof(string)), StringComparison.Ordinal);
			Assert.Equal(Answer(oracle.Assembly, input, typeof(string)), Answer(Patient(checkedOne.Assembly), input, typeof(string)));
		}
	}

	[Fact]
	public void Fixtures()
	{
		if (!Requested)
			return;

		// One or some of them, by their places in the list, where a run is to be narrowed.
		var only = Environment.GetEnvironmentVariable("DOTGRAM_REENTRY_HARNESS_ONLY") is { } some
			? some.Split(',').Select(int.Parse).Select(at => Named[at]).ToArray()
			: Named;

		var tally = Run(only, 5, 3, "reentry-harness-fixtures.txt");

		Assert.Equal(only.Length, tally.Grammars);
		Assert.True(tally.Differ == 0, string.Join("\n\n", tally.Problems.Take(10)));

		if (only.Any(static one => one.StartsWith(ValuedTop, StringComparison.Ordinal)))
			Assert.True(tally.Resplit > 0, "no valued fixture was split differently from the oracle: the classifier saw nothing");
	}

	/// <summary>
	/// The grammars a check on the position answers otherwise: found, told and counted in every reading; every input up to
	/// four items ends; and some input the parser without the check accepted is refused, so each is a change and not a
	/// grammar that merely looks like one.
	/// </summary>
	[Fact]
	public void Known_disagreements_are_counted()
	{
		foreach (var (grammar, why) in Known)
		{
			var changed = 0;

			foreach (var direct in new[] { true, false })
				foreach (var tape in new[] { false, true })
					foreach (var buffered in new[] { false, true })
					{
						var checkedOne = Build(grammar, direct, tape, buffered, unchecked_: false)!;
						var oracle     = Build(grammar, direct, tape, buffered, unchecked_: true)!;

						Assert.True(checkedOne.Marked, why);
						Assert.Contains("reentries", checkedOne.Source, StringComparison.Ordinal);

						if (buffered)
							continue;

						foreach (var input in Inputs(Alphabet(grammar), 4))
						{
							var got      = Answer(Patient(checkedOne.Assembly), input, typeof(string));
							var expected = Answer(oracle.Assembly, input, typeof(string));

							Assert.True(got != "LOOP" && !got.StartsWith("EXC", StringComparison.Ordinal), $"\"{input}\": {got}\n{grammar}");

							if (expected.StartsWith("ok@", StringComparison.Ordinal) && !got.StartsWith("ok@", StringComparison.Ordinal))
								changed++;
						}
					}

			Assert.True(changed > 0, $"no input the parser without the check accepted is refused: {why}\n{grammar}");
		}
	}

	/// <summary>
	/// The changes the release notes name, answer by answer, by methods and in the engine: what the parser without the count
	/// answered, and what the counted one answers. A grammar whose counted cycle is no chain is refused by the build, and
	/// answers so with the chain test taken away.
	/// </summary>
	[Theory]
	[InlineData("T : @int = x: F & when @(x >= 5) => @(x)\nF : @int = eof => @(0) | @Still & g: F => @(g + 1)", "", "ok@0 5", "no@0", true)]
	[InlineData("T : @int = x: G & when @(x >= 5) => @(x)\nG : @int = 'a' => @(1) | @Still & g: G & 'b'? => @(g + 1)", "a", "ok@1 5", "no@", false)]
	[InlineData("context : @Ctx\nT = A & eof\nA = @Still & when @(context.Bump() < 10) & A & 'b' | when @(context.Depth >= 5) & 'a'", "a", "ok@1", "no@", true)]
	[InlineData("context : @Ctx\nT = A & eof\nA = @Still & when @(context.Bump() < 10) & A & 'b' | when @(context.Depth >= 5) & 'a'", "ab", "ok@2", "no@", true)]
	[InlineData("context : @Ctx\nT = A & 'x' | when @(context.Depth >= 5) & 'a'\nA = 'a' | @Still & when @(context.Bump() < 10) & A & 'b'", "a", "ok@1", "no@", true)]
	[InlineData("context : @Ctx\nT = A\nA = when @(context.Depth >= 5) & 'x' | when @(context.Bump() > 0) & @Still & A", "x", "ok@1", "no@", true)]
	public void The_changed_answers_are_the_ones_the_notes_name(string grammar, string input, string before, string after, bool chain)
	{
		foreach (var direct in new[] { true, false })
		{
			Assert.Equal(chain, Build(grammar, direct, tape: false, buffered: false, unchecked_: false) is not null);

			var oracle     = Build(grammar, direct, tape: false, buffered: false, unchecked_: true)!;
			var checkedOne = Build(grammar, direct, tape: false, buffered: false, unchecked_: false, chainTest: chain)!;

			Assert.StartsWith(before, Answer(Patient(oracle.Assembly), input, typeof(string)), StringComparison.Ordinal);
			Assert.StartsWith(after, Answer(Patient(checkedOne.Assembly), input, typeof(string)), StringComparison.Ordinal);
		}
	}

	[Fact]
	public void Enumeration()
	{
		if (!Requested)
			return;

		var tally = Run(Enumerated(), Wide ? 4 : 3, 2, Wide ? "reentry-harness-wide.txt" : "reentry-harness-enumeration.txt");

		Assert.True(tally.Marked > 0);
		Assert.True(tally.Valued > 0 && tally.Resplit > 0, "no valued top was built and split differently from the oracle: the classifier saw nothing");
		Assert.True(tally.Differ == 0, string.Join("\n\n", tally.Problems.Take(10)));
	}
}
