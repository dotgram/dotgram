using System;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a construction throws on the immediate carrier is held, where the grammar says its
/// constructions may throw, and thrown only where the tape would have thrown it: the two
/// carriers answer every shape alike, exceptions included.
/// </summary>
/// <remarks>
/// <para>
/// On the tape a construction runs once the parse has accepted, or where a guard asks for its
/// value, so one that throws on a reading the parse gives up is never run. Carried immediately
/// it runs where its alternative is read; the reader holds what it throws, puts the held
/// exception back with its marks wherever a reading is given up, and throws it at acceptance
/// or before a guard that asks for a value built since its rule began (§7.5,
/// Machine.Immediate.cs). These are the shapes that has to get right, each read on both carriers
/// and held to the same answer: the verdict and the value, or the exception's type and message.
/// </para>
/// <para>
/// <see cref="ExpressionLanguage.CarrierAgreementTests"/> asks the same of the expression
/// language over ten thousand texts; this asks it of one shape at a time, so that a shape that
/// breaks says which.
/// </para>
/// </remarks>
public sealed class HeldExceptionTests
{
	const string Members =
		"public static int Boom(string text) { throw new System.InvalidOperationException(\"boom \" + text); }\n" +
		"public static int Bang(string text) { throw new System.InvalidOperationException(\"bang \" + text); }\n" +
		"public static int Count(string text) { return int.Parse(text); }\n" +
		"public static int Nonzero(string text) { return text == \"0\" ? Boom(text) : int.Parse(text); }\n" +
		"public static int Ran;\n" +
		"public static int Noted(int value) { Ran++; return value; }\n" +
		"public static int Calls;\n" +
		"public static int Over(string text) { Calls++; return int.Parse(text); }\n";

	const string Rules =
		"Bad  : @int = d: Std.Digits => @(Boom(d))\n" +
		"Good : @int = d: Std.Digits => @(Count(d))\n";

	/// <summary>A thrower in an alternative the parse gives up is a refusal, or the other alternative's answer; one in the alternative that stands throws.</summary>
	[Theory]
	[InlineData("12y", "accepted 12")]
	[InlineData("12z", "NoMatch at 2: Expected 'x' or 'y'.")]
	[InlineData("12x", "threw InvalidOperationException: boom 12")]
	public void An_alternative_given_up(string input, string expected)
	{
		Alike(Rules + "Start : @int = b: Bad & 'x' => @(b) | g: Good & 'y' => @(g)\nparse Start\n", input, expected);
	}

	/// <summary>A thrower in a turn the loop gives back goes with the turn; one in a turn that stands throws.</summary>
	[Theory]
	[InlineData("5y", "accepted 5")]
	[InlineData("55y", "threw InvalidOperationException: boom 5")]
	public void A_turn_given_back(string input, string expected)
	{
		Alike(
			"Item  : @int = d: ['0'..'9'] => @(Boom(d))\n" +
			"Start : @int = items: Item* & last: ['0'..'9'] & 'y' => @(Count(last))\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>A guard that asks for the value throws before it is asked, where the tape builds the value for it — whether the alternative would have stood or not.</summary>
	[Theory]
	[InlineData("12x", "threw InvalidOperationException: boom 12")]
	[InlineData("12y", "threw InvalidOperationException: boom 12")]
	public void A_guard_asking_for_the_value(string input, string expected)
	{
		Alike(Rules + "Start : @int = v: Bad & when @(v > 0) & 'x' => @(v) | g: Good & 'y' => @(g)\nparse Start\n", input, expected);
	}

	/// <summary>A guard that reads text only builds nothing on the tape, and throws nothing here: the alternative is given up with what it held.</summary>
	[Theory]
	[InlineData("12ay", "accepted 12")]
	[InlineData("12qz", "NoMatch at 3: Expected 'x' or 'y'.")]
	[InlineData("12qx", "threw InvalidOperationException: boom 12")]
	public void A_guard_asking_for_text(string input, string expected)
	{
		Alike(
			Rules +
			"Start : @int = v: Bad & t: ['a'..'z'] & when @(t == \"q\") & 'x' => @(v)\n" +
			"             | d: Std.Digits & ['a'..'z'] & 'y' => @(Count(d))\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>A guard naming a value, in a rule read in parts: the flag beside the value's local is handed down to the part with it.</summary>
	[Theory]
	[InlineData("12qx", "accepted 12")]
	[InlineData("12ay", "threw InvalidOperationException: boom 12")]
	[InlineData("12az", "NoMatch at 3: Expected 'y'.")]
	public void A_guard_in_a_part(string input, string expected)
	{
		Alike(
			Rules +
			"Start : @int = v: Good & t: ['a'..'z'] & when @(v > 0 && t == \"q\") & 'x' => @(v)\n" +
			"             | w: Bad & ['a'..'z'] & 'y' => @(w)\n" +
			"parse Start\n",
			input, expected, partSize: 1);
	}

	/// <summary>Of two throwers in the reading that stands, the first in reading order is the one thrown: the tape builds in that order and never reaches the second.</summary>
	/// <remarks>The second alternative keeps the grammar off the flat rendering, which builds only once the whole parse is decided and holds nothing.</remarks>
	[Theory]
	[InlineData("1,2", "threw InvalidOperationException: boom 1")]
	[InlineData("1!", "accepted 1")]
	public void The_first_of_two_throwers(string input, string expected)
	{
		Alike(
			"Bad   : @int = d: Std.Digits => @(Boom(d))\n" +
			"Worse : @int = d: Std.Digits => @(Bang(d))\n" +
			"Start : @int = a: Bad & ',' & b: Worse => @(a + b) | d: Std.Digits & '!' => @(Count(d))\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>A guard names the second of two throwers: the tape builds that member and throws its exception, not the first one raised, and so does the reader — the exception held first is not the one asked for.</summary>
	[Theory]
	[InlineData("1,2y", "threw InvalidOperationException: bang 2")]
	[InlineData("1,2x", "threw InvalidOperationException: bang 2")]
	public void A_guard_naming_the_second_thrower(string input, string expected)
	{
		Alike(
			"Bad   : @int = d: Std.Digits => @(Boom(d))\n" +
			"Worse : @int = d: Std.Digits => @(Bang(d))\n" +
			"Start : @int = a: Bad & ',' & b: Worse & when @(b > 0) & 'x' => @(a + b)\n" +
			"             | d: Std.Digits & ',' & Std.Digits & 'y' => @(Count(d))\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>The same, in a rule read in parts: the flag that names the exception travels with the local it belongs to.</summary>
	[Theory]
	[InlineData("1,2y", "threw InvalidOperationException: bang 2")]
	[InlineData("1,2x", "threw InvalidOperationException: bang 2")]
	public void A_guard_naming_the_second_thrower_in_a_part(string input, string expected)
	{
		Alike(
			"Bad   : @int = d: Std.Digits => @(Boom(d))\n" +
			"Worse : @int = d: Std.Digits => @(Bang(d))\n" +
			"Start : @int = a: Bad & ',' & b: Worse & when @(b > 0) & 'x' => @(a + b)\n" +
			"             | d: Std.Digits & ',' & Std.Digits & 'y' => @(Count(d))\n" +
			"parse Start\n",
			input, expected, partSize: 1);
	}

	/// <summary>Read from a <c>TextReader</c> a window at a time, the reading holds and throws the same.</summary>
	[Theory]
	[InlineData("12y", "accepted 12")]
	[InlineData("12z", "NoMatch at 2: Expected 'x' or 'y'.")]
	[InlineData("12x", "threw InvalidOperationException: boom 12")]
	public void A_buffered_reading(string input, string expected)
	{
		var grammar = Rules + "Start : @int = b: Bad & 'x' => @(b) | g: Good & 'y' => @(g)\nparse Start\n";

		foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName = "Grammar", Carrier = carrier, ConstructionsMayThrow = true, BufferedInput = true, CSharpScanner = RoslynCSharpScanner.Instance,
			});

			Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

			var assembly = EmittedCode.Compile(Assert.Single(compiled.Sources).Text, declarationMembers: Members);
			var type     = assembly.GetType("Grammar")!;
			var read     = type.GetMethod("TryParseStart", [typeof(System.IO.TextReader), typeof(int?), typeof(int?)])!;

			string answer;

			try
			{
				var match = read.Invoke(null, [new System.IO.StringReader(input), 1, null])!;

				object? Read(string name)
				{
					return match.GetType().GetProperty(name)!.GetValue(match);
				}

				answer = (bool)Read("IsSuccess")!
					? "accepted " + Read("Value")
					: $"{Read("Outcome")} at {Read("Position")}: {Read("Error")}";
			}
			catch (TargetInvocationException thrown) when (thrown.InnerException is { } inner)
			{
				answer = $"threw {inner.GetType().Name}: {inner.Message}";
			}

			Assert.True(expected == answer, $"{carrier}, buffered, on \"{input}\": expected {expected}, got {answer}.");
		}
	}

	/// <summary>
	/// A value a guard names, captured again on a later turn after its earlier capture threw and was
	/// given up, and another alternative's thrower was held at the same place in the journal since:
	/// the guard asks only for what this capture built, as the tape builds only it.
	/// </summary>
	[Theory]
	[InlineData("0!5;,y", "accepted 2")]
	[InlineData("0!5;,z", "threw InvalidOperationException: boom 0")]
	public void A_value_captured_again_after_its_thrower_was_given_up(string input, string expected)
	{
		Alike(
			"Div   : @int = d: ['0'..'9'] => @(Nonzero(d))\n" +
			"Other : @int = d: ['0'..'9'] => @(Boom(d))\n" +
			"Turn  : @int = x: Div & ';' & when @(x > 0) & ',' => @(x)\n" +
			"             | o: Other & '!' => @(o)\n" +
			"Start : @int = items: Turn* & 'z' => @(1)\n" +
			"             | ['0'..'9'] & '!' & ['0'..'9'] & ';' & ',' & 'y' => @(2)\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>The same in a fold, whose steps capture the value the guard names one after another.</summary>
	[Theory]
	[InlineData("1+0!+5;y", "accepted 2")]
	[InlineData("1+0!+5;z", "threw InvalidOperationException: boom 0")]
	public void A_fold_step_captured_again_after_its_thrower_was_given_up(string input, string expected)
	{
		Alike(
			"Div   : @int = d: ['0'..'9'] => @(Nonzero(d))\n" +
			"Other : @int = d: ['0'..'9'] => @(Boom(d))\n" +
			"E     : @int = l: E & '+' & r: Div & ';' & when @(r > 0) => @(l + r)\n" +
			"             | l: E & '+' & o: Other & '!' => @(l + o)\n" +
			"             | d: ['0'..'9'] => @(Nonzero(d))\n" +
			"Start : @int = e: E & 'z' => @(e)\n" +
			"             | ['0'..'9'] & '+' & ['0'..'9'] & '!' & '+' & ['0'..'9'] & ';' & 'y' => @(2)\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>
	/// A construction over a value whose own construction threw does not run: the tape would have
	/// thrown before it, and what it does with the default it would be handed — here, count — is
	/// not done for a reading the tape never builds.
	/// </summary>
	[Theory]
	[InlineData("12xy", "threw InvalidOperationException: boom 12")]
	[InlineData("12xz", "accepted 12")]
	public void A_construction_over_a_thrower_does_not_run(string input, string expected)
	{
		const string Grammar =
			"Bad   : @int = d: Std.Digits => @(Boom(d))\n" +
			"Outer : @int = b: Bad & 'x' => @(Noted(b))\n" +
			"Start : @int = o: Outer & 'y' => @(o) | d: Std.Digits & 'x' & 'z' => @(Count(d))\n" +
			"parse Start\n";

		foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var assembly = Compiled(Grammar, carrier);
			var answer   = Answer(assembly, input);

			Assert.True(expected == answer, $"{carrier} on \"{input}\": expected {expected}, got {answer}.");
			Assert.Equal(0, (int)assembly.GetType("Grammar")!.GetField("Ran")!.GetValue(null)!);
		}
	}

	/// <summary>
	/// Once an exception is held, a construction whose value nothing asks for while reading does not
	/// run: a refused list of elements that each throw runs one construction and catches one
	/// exception, not one an element, as the tape runs none; a list that stands throws the first.
	/// </summary>
	[Theory]
	[InlineData("99999999999,99999999999,99999999999,y", "NoMatch at 36: Expected Digits or 'x'.", 0, 1)]
	[InlineData("99999999999,1,99999999999,x",           "threw OverflowException: Value was either too large or too small for an Int32.", 1, 1)]
	[InlineData("1,2,3,x",                               "accepted 3", 3, 3)]
	public void Consecutive_throwers_run_once(string input, string expected, int onTheTape, int immediately)
	{
		Counted(
			"Item  : @int = d: Std.Digits & ',' => @(Over(d))\n" +
			"Start : @int = xs: Item* & 'x' => @(xs.Length)\n" +
			"parse Start\n",
			input, expected, onTheTape, immediately);
	}

	/// <summary>
	/// Where each element's first alternative throws and is given up, the held exception goes with
	/// it and the next element is read with nothing held, so its thrower runs too: one caught
	/// exception an element, on an input both carriers accept. What the hold leaves linear.
	/// </summary>
	[Theory]
	[InlineData("99999999999,99999999999,99999999999,x", "accepted 3", 0, 3)]
	[InlineData("99999999999,7;x",                       "accepted 2", 1, 2)]
	public void A_thrower_given_up_on_every_element(string input, string expected, int onTheTape, int immediately)
	{
		Counted(
			"Num   : @int = d: Std.Digits => @(Over(d))\n" +
			"Item  : @int = n: Num & ';' => @(n) | Std.Digits & ',' => @(0)\n" +
			"Start : @int = xs: Item* & 'x' => @(xs.Length)\n" +
			"parse Start\n",
			input, expected, onTheTape, immediately);
	}

	/// <summary>
	/// A guard asks for a value built three rules deep, after an exception is held: everything that
	/// value is made of is built for it, so the guard sees 3 and not a default — the alternative
	/// stands, and the exception held before it is thrown at acceptance, as the tape throws it.
	/// </summary>
	[Theory]
	[InlineData("5,1x", "threw InvalidOperationException: boom 5")]
	[InlineData("5,2x", "accepted 7")]
	public void A_guard_asks_for_a_value_built_from_others(string input, string expected)
	{
		Alike(
			"Bad   : @int = d: Std.Digits => @(Boom(d))\n" +
			"C     : @int = d: Std.Digits => @(Count(d))\n" +
			"B     : @int = c: C => @(c + 1)\n" +
			"A     : @int = b: B => @(b + 1)\n" +
			"Start : @int = x: Bad & ',' & a: A & when @(a == 3) & 'x' => @(x + a)\n" +
			"             | d: Std.Digits & ',' & e: Std.Digits & 'x' => @(Count(d) + Count(e))\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>
	/// A construction a guard asks for, throwing after another exception is held: it is held under
	/// its own value and the guard throws it — not the one held first — as the tape, which builds
	/// the asked value at the guard and nothing else yet, throws it there.
	/// </summary>
	[Theory]
	[InlineData("1:5!99999999999!x", "threw OverflowException: Value was either too large or too small for an Int32.", 2, 2)]
	[InlineData("1:5!6!y",           "threw InvalidOperationException: boom 1", 2, 2)]
	[InlineData("1:5!6!z",           "NoMatch at 6: Expected Digits or 'y'.", 4, 4)]
	public void A_guard_asks_for_a_thrower_after_another_is_held(string input, string expected, int onTheTape, int immediately)
	{
		Counted(
			Rules +
			"Num   : @int = d: Std.Digits => @(Over(d))\n" +
			"Item  : @int = n: Num & when @(n > 0) & '!' => @(n)\n" +
			"Start : @int = b: Bad & ':' & xs: Item* & 'y' => @(b + xs.Length)\n" +
			"parse Start\n",
			input, expected, onTheTape, immediately);
	}

	/// <summary>
	/// Only an exception still held stops a construction: one held in an alternative given up went
	/// with it, and the next alternative's thrower runs and is the one thrown.
	/// </summary>
	[Theory]
	[InlineData("12y", "threw InvalidOperationException: bang 12")]
	[InlineData("12x", "threw InvalidOperationException: boom 12")]
	public void A_thrower_after_one_given_up(string input, string expected)
	{
		Alike(
			Rules +
			"Worse : @int = d: Std.Digits => @(Bang(d))\n" +
			"Start : @int = b: Bad & 'x' => @(b) | w: Worse & 'y' => @(w)\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>A thrower inside a lookahead is read and given back, on both carriers.</summary>
	[Fact]
	public void A_lookahead()
	{
		Alike(Rules + "Start : @int = ?=Bad & g: Good & 'y' => @(g)\nparse Start\n", "12y", "accepted 12");
	}

	/// <summary>A fold step that throws: held through the turns, thrown where the fold stands, dropped where the alternative around it is given up.</summary>
	[Theory]
	[InlineData("1+2z", "accepted 1")]
	[InlineData("1+2y", "threw InvalidOperationException: boom 1")]
	public void A_fold_step(string input, string expected)
	{
		Alike(
			"Num   : @int = d: ['0'..'9'] => @(Count(d))\n" +
			"Expr  : @int = l: Expr & '+' & r: Num => @(Boom(l.ToString())) | n: Num => @(n)\n" +
			"Start : @int = e: Expr & 'y' => @(e) | d: ['0'..'9'] & '+' & ['0'..'9'] & 'z' => @(Count(d))\n" +
			"parse Start\n",
			input, expected);
	}

	/// <summary>A grammar with §7.8 marks holds the exception beside the mark depth, and puts both back together.</summary>
	[Theory]
	[InlineData("12y", "accepted 12")]
	[InlineData("12x", "threw InvalidOperationException: boom 12")]
	public void Under_a_mark(string input, string expected)
	{
		Alike(
			"state : @int\n" +
			Rules +
			"Start : @int = b: Bad with state @(1) & 'x' => @(b) | g: Good & 'y' => @(g)\n" +
			"parse Start\n",
			input, expected, mustContain: "marked");
	}

	/// <summary>The publication without the <c>Try</c> prefix throws the construction's own exception, not the refusal's <c>FormatException</c>.</summary>
	[Fact]
	public void Parse_throws_the_constructions_exception()
	{
		var grammar = Rules + "Start : @int = b: Bad & 'x' => @(b) | g: Good & 'y' => @(g)\nparse Start\n";

		foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var assembly = Compiled(grammar, carrier);

			Assert.Equal("threw InvalidOperationException: boom 12", Parsed(assembly, "12x"));
			Assert.Equal("threw FormatException",                    Parsed(assembly, "12z").Split(':')[0]);
			Assert.Equal("value 12",                                 Parsed(assembly, "12y"));
		}
	}

	/// <summary>A machine that builds nothing holds nothing: no field, no catch, the output it had. The tape holds nothing either, and neither does the flat rendering, which builds only once the whole parse is decided.</summary>
	[Fact]
	public void A_machine_without_constructions_holds_nothing()
	{
		var bare = Source("Start = Std.Digits & 'x' | Std.Digits & 'y'\nparse Start\n", CarrierKind.Immediate);

		Assert.DoesNotContain("Faulted_DotGram",   bare, StringComparison.Ordinal);
		Assert.DoesNotContain(Handler,             bare, StringComparison.Ordinal);

		const string Built = Rules + "Start : @int = b: Bad & 'x' => @(b) | g: Good & 'y' => @(g)\nparse Start\n";

		var built = Source(Built, CarrierKind.Immediate);

		Assert.Contains("Faulted_DotGram", built, StringComparison.Ordinal);
		Assert.Contains("Thrown_DotGram",  built, StringComparison.Ordinal);

		var tape = Source(Built, CarrierKind.Deferred);

		Assert.DoesNotContain("Faulted_DotGram", tape, StringComparison.Ordinal);

		var flat = Source(Rules + "Start : @int = b: Bad & 'x' => @(b)\nparse Start\n", CarrierKind.Immediate);

		Assert.DoesNotContain("ImmediateValues_DotGram", flat, StringComparison.Ordinal);
		Assert.DoesNotContain("Faulted_DotGram", flat, StringComparison.Ordinal);
	}

	/// <summary>
	/// A grammar that does not say its constructions may throw holds nothing: the immediate machine
	/// is the one it was before the hold existed, and lets a construction's exception out where it
	/// is thrown, also from a reading the parse then gives up.
	/// </summary>
	[Fact]
	public void A_grammar_that_does_not_ask_holds_nothing()
	{
		const string Built = Rules + "Start : @int = b: Bad & 'x' => @(b) | g: Good & 'y' => @(g)\nparse Start\n";

		var source = Source(Built, CarrierKind.Immediate, constructionsMayThrow: false);

		Assert.Contains("ImmediateValues_DotGram",       source, StringComparison.Ordinal);
		Assert.DoesNotContain("Faulted_DotGram", source, StringComparison.Ordinal);
		Assert.DoesNotContain("Thrown_DotGram",  source, StringComparison.Ordinal);
		Assert.DoesNotContain(Handler,           source, StringComparison.Ordinal);

		var answer = Answer(EmittedCode.Compile(source, declarationMembers: Members), "12y");

		Assert.Equal("threw InvalidOperationException: boom 12", answer);

		// The tape is what it was whichever is said.
		Assert.Equal(
			Source(Built, CarrierKind.Deferred, constructionsMayThrow: false),
			Source(Built, CarrierKind.Deferred, constructionsMayThrow: true));
	}

	/// <summary>The handler a held construction call stands in.</summary>
	const string Handler = "catch (global::System.Exception thrown)";

	/// <summary>Both carriers read the input and answer the same: the verdict and the value, or the exception.</summary>
	static void Alike(string grammar, string input, string expected, int? partSize = null, string? mustContain = null)
	{
		foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var source = Source(grammar, carrier, partSize);

			if (carrier == CarrierKind.Immediate)
			{
				Assert.Contains("ImmediateValues_DotGram", source, StringComparison.Ordinal);

				if (mustContain is not null)
					Assert.Contains(mustContain, source, StringComparison.Ordinal);
			}

			var answer = Answer(EmittedCode.Compile(source, declarationMembers: Members), input);

			Assert.True(expected == answer, $"{carrier} on \"{input}\": expected {expected}, got {answer}.");
		}
	}

	/// <summary>
	/// <see cref="Alike"/>, and how many times <c>Over</c> ran on each carrier: what the reading paid
	/// in constructions run, and so in exceptions caught, for the answer.
	/// </summary>
	static void Counted(string grammar, string input, string expected, int onTheTape, int immediately)
	{
		foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var assembly = Compiled(grammar, carrier);
			var answer   = Answer(assembly, input);
			var calls    = (int)assembly.GetType("Grammar")!.GetField("Calls")!.GetValue(null)!;

			Assert.True(expected == answer, $"{carrier} on \"{input}\": expected {expected}, got {answer}.");
			Assert.True(
				calls == (carrier == CarrierKind.Deferred ? onTheTape : immediately),
				$"{carrier} on \"{input}\": Over ran {calls} times.");
		}
	}

	static Assembly Compiled(string grammar, CarrierKind carrier)
	{
		return EmittedCode.Compile(Source(grammar, carrier), declarationMembers: Members);
	}

	static string Source(string grammar, CarrierKind carrier, int? partSize = null, bool constructionsMayThrow = true)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Carrier = carrier, PartSize = partSize, ConstructionsMayThrow = constructionsMayThrow,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

		return Assert.Single(compiled.Sources).Text;
	}

	/// <summary>What <c>TryParseStart</c> answered: the value, the refusal, or what it threw.</summary>
	static string Answer(Assembly assembly, string input)
	{
		var type = assembly.GetType("Grammar")!;

		try
		{
			var match = type.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;

			object? Read(string name)
			{
				return match.GetType().GetProperty(name)!.GetValue(match);
			}

			return (bool)Read("IsSuccess")!
				? "accepted " + Read("Value")
				: $"{Read("Outcome")} at {Read("Position")}: {Read("Error")}";
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is { } inner)
		{
			return $"threw {inner.GetType().Name}: {inner.Message}";
		}
	}

	/// <summary>What <c>ParseStart</c> answered: the value, or what it threw.</summary>
	static string Parsed(Assembly assembly, string input)
	{
		var type = assembly.GetType("Grammar")!;

		try
		{
			return "value " + type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, [input]);
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is { } inner)
		{
			return $"threw {inner.GetType().Name}: {inner.Message}";
		}
	}
}
