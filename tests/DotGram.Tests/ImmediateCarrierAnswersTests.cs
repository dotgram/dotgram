using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A grammar whose answers depend on its constructions running as they are read, read by every machine it
/// can be read by: methods, which carry it immediately; the engine for a whole parse; and the engine
/// reading one element a step, or one match of a <c>find</c> at a time.
/// </summary>
/// <remarks>
/// <para>
/// The grammar is FIX's length-and-data pair (<c>DotGram.Finance.Fix.FixGrammar</c>) in small: a
/// length field's construction records, in <c>context</c>, that the next field is data of that
/// length, and the next field's <c>switch</c> reads it to decide how the field is read. Carried
/// immediately the selector sees the length; carried deferred it sees the context as it was before,
/// and the data, which holds the separator the length is there to protect, is read as text and cut
/// at it.
/// </para>
/// <para>
/// The engine records what it reads and builds once the reading stands. Under the immediate carrier,
/// asked for or left to choose, it builds a construction that uses the context where it is read, so
/// every machine answers alike, and a publication added beside a parse (which can move the parse onto
/// the engine) changes nothing the parse answers. Named, the tape keeps its order, and
/// <see cref="The_tape_named_misreads_the_pair"/> shows what that order answers. The pair is never
/// read flat: its recognizer and its recovery keep it off the flat path.
/// </para>
/// </remarks>
public sealed class ImmediateCarrierAnswersTests
{
	const string Context = """
		context : @Pair

		""";

	/// <summary>The pair's fields, without the rule that repeats them.</summary>
	const string Fields = Context + """
		Sep = ';'

		Tag  : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))
		Size : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))
		Text = (?!Sep & any)+

		Field : @string =
			wire: (tag: Tag & '=' & switch @(context.Kind(tag)) {
				case 0: Text
				case 1: Size
				case 2: @ReadData
			}) & end: (Sep | eof)
			=> @(context.Built(tag, wire))

		""";

	/// <summary>The pair repeated, written as a whole parse, a step at a time and a match at a time.</summary>
	const string Grammar = Fields + """
		Fields : @string[] = Field* recover Sep => @("bad:" + parserText.ToString())

		parse Fields as ParseFields
		parse Fields as ReadFields yield : @string
		find Field as FindFields
		""";

	// Tag 9 is a length, and the field after it is data of that length (FIX's RawDataLength and
	// RawData), which may hold the separator itself. The recognizer reads the length from a field of
	// the host, not from the context: one handed the context reads a window (docs/syntax.md §7.1),
	// which only the host's generated input type gives. What decides the reading is the selector.
	// Seen, Mode and Ok are a length kept and asked about, for the shapes around the pair.
	const string Members = """
		public sealed class Pair
		{
			int _expected;
			int _last = -1;
			int _calls;

			public readonly System.Text.StringBuilder Log = new System.Text.StringBuilder();

			public int Kind(int tag)
			{
				var expected = _expected;

				_expected = 0;

				if (tag == expected)
					return 2;

				return tag == 9 ? 1 : 0;
			}

			public string Built(int tag, string wire)
			{
				var value = wire.Substring(wire.IndexOf('=') + 1);

				Log.Append("built" + tag + ",");

				if (tag == 9)
				{
					_expected = 10;
					_size     = int.Parse(value);
				}

				return tag + "=" + value;
			}

			public int Seen(int n)
			{
				Log.Append("seen" + n + ",");
				_last = n;

				return n;
			}

			public int Boom(int n)
			{
				_calls++;
				Log.Append("boom" + _calls + ",");

				if (_calls == 1)
					throw new System.InvalidOperationException("first boom");

				_last = n;

				return n;
			}

			public int Five(int n)
			{
				Log.Append("five" + n + ",");

				if (n == 5)
					throw new System.InvalidOperationException("five");

				_last = n;

				return n;
			}

			public int Mode()
			{
				return _last == 9 ? 1 : 0;
			}

			public bool Ok()
			{
				return _last != 9;
			}
		}

		static int _size;

		static bool ReadData(System.ReadOnlySpan<char> input, ref int position)
		{
			if (position + _size > input.Length)
				return false;

			position += _size;

			return true;
		}
		""";

	public static TheoryData<string, string> Samples => new()
	{
		{ "9=5;10=ab;cd;",          "9=5 | 10=ab;cd" },
		{ "9=5;10=ab;cd",           "9=5 | 10=ab;cd" },
		{ "1=x;9=1;10=;;2=y;",      "1=x | 9=1 | 10=; | 2=y" },
		{ "9=3;10=9=1;9=2;10=;;",   "9=3 | 10=9=1 | 9=2 | 10=;;" },
	};

	[Theory]
	[MemberData(nameof(Samples))]
	public void Every_machine_reads_the_pair_as_the_methods_do(string wire, string expected)
	{
		foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Immediate })
		{
			foreach (var direct in new[] { true, false })
			{
				var compiled = Compile(Grammar, carrier, direct);

				Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);
				Assert.Contains(compiled.Plan!.Machines, one => one.Publications.Any(publication => publication.MethodName == "ReadFields") &&
					one.Strategy == ReadingStrategy.Jump);

				if (!direct)
					Assert.All(compiled.Plan.Machines, one => Assert.NotEqual(ReadingStrategy.Reader, one.Strategy));

				var host = Host(compiled);

				Assert.Equal(expected, Read(host, "ParseFields", wire));
				Assert.Equal(expected, Read(host, "ReadFields", wire));
				Assert.Equal(expected, Read(host, "FindFields", wire));
			}
		}
	}

	/// <summary>
	/// The same machine, carried deferred because the author said so, cuts the data at the separator it
	/// holds: the tape builds after the reading, and a carrier named is the order asked for.
	/// </summary>
	[Fact]
	public void The_tape_named_misreads_the_pair()
	{
		var compiled = Compile(Grammar, CarrierKind.Deferred, direct: false);

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

		Assert.Equal("9=5 | 10=ab | bad:cd", Read(Host(compiled), "ParseFields", "9=5;10=ab;cd;"));
	}

	/// <summary>
	/// A <c>find</c> of a whole message put beside its parse puts the machine on the engine (a rule
	/// published with <c>find</c> is not read by methods), and the parse answers as it did by methods.
	/// </summary>
	[Fact]
	public void A_find_beside_a_parse_changes_nothing_the_parse_answers()
	{
		const string rules = Fields + """
			Message : @string[] = Field+
			parse Message as ParseMessage
			""";

		var alone  = Compile(rules, CarrierKind.Auto, direct: true);
		var beside = Compile(rules + "\nfind Message as FindMessages\n", CarrierKind.Auto, direct: true);

		Assert.Contains(alone.Plan!.Machines, one => one.Strategy == ReadingStrategy.Reader);
		Assert.All(beside.Plan!.Machines, one => Assert.Equal(ReadingStrategy.Jump, one.Strategy));
		Assert.DoesNotContain(beside.Diagnostics, one => one.Severity != GramSeverity.Info);

		Assert.Equal("9=5 | 10=ab;cd", Read(Host(alone), "ParseMessage", "9=5;10=ab;cd;"));
		Assert.Equal("9=5 | 10=ab;cd", Read(Host(beside), "ParseMessage", "9=5;10=ab;cd;"));
		Assert.Equal("9=5 | 10=ab;cd", Read(Host(beside), "FindMessages", "9=5;10=ab;cd;"));
	}

	public static TheoryData<string, string, string, string> Shapes => new()
	{
		// A selector read after a length a captured lookahead recorded: the methods refuse the
		// lookahead, so every machine is the engine, which builds what it looked at as it is read.
		{
			"a captured lookahead",
			Context + """
			Len  : @int = t: ['0'..'9']+ => @(context.Seen(int.Parse(t.ToString())))
			Text = (?!';' & any)*
			Raw  = any*

			Start : @string = peek: ?=Len & ['0'..'9']+ & '=' & body: (switch @(context.Mode()) {
				case 0: Text
				case 1: Raw
			}) & ';'? & eof => @(peek + "|" + body.ToString())

			parse Start as ParseStart
			""",
			"ParseStart", "9=a;b"
		},

		// A rule that captures the length, read only as a lookahead: nothing a lookahead reads is built, so
		// the selector after it sees no length, by methods or on the engine.
		{
			"a positive lookahead of a rule that captures a builder",
			Context + Looked.Replace("LOOK", "?=Len2", StringComparison.Ordinal),
			"ParseStart", "9=a;b"
		},
		{
			"a negative lookahead of a rule that captures a builder",
			Context + Looked.Replace("LOOK", "?!(Len2 & 'x')", StringComparison.Ordinal),
			"ParseStart", "9=a;b"
		},
		{
			"a negative lookahead of a rule that captures a builder, the call alone",
			Context + Looked.Replace("LOOK", "?!Len2", StringComparison.Ordinal).Replace("& '=' => @(n)", "& 'x' => @(n)", StringComparison.Ordinal),
			"ParseStart", "9=a;b"
		},

		// A rule that captures the length, called where nothing captures it: nothing under the call is built.
		{
			"a call nothing captures, of a rule that captures a builder",
			Context + Looked.Replace("LOOK & ['0'..'9']+ & '='", "Len2", StringComparison.Ordinal),
			"ParseStart", "9=a;b"
		},

		// The hook comes before the construction it would see, read once, with trivia around it.
		{
			"a hook before its own construction, with trivia",
			Context + """
			trivia = { ' '* }

			Tag  : @int = t: { ['0'..'9']+ } => @(int.Parse(t.ToString()))
			Word = { ['a'..'z']+ }

			One : @string = tag: Tag & when @(context.Ok()) & w: Word => @(context.Seen(tag).ToString() + w.ToString())
			parse One as ParseOne
			find One as FindOne
			""",
			"ParseOne", "9 ab"
		},

		// A length read without a capture is built by no carrier, so the guard after it never sees it.
		{
			"a builder nothing captures",
			Context + """
			Len   : @int = t: ['0'..'9']+ => @(context.Seen(int.Parse(t.ToString())))
			Item  : @string = Len & '=' & when @(context.Ok()) & w: ['a'..'z']+ & ';' => @(w.ToString())
			Items : @string[] = Item+
			parse Items as ParseItems
			find Items as FindItems
			""",
			"ParseItems", "9=ab;1=cd;"
		},

		// An alternative that ends in the builder, and one that begins with the hook.
		{
			"a builder and a hook in two alternatives",
			Context + """
			Len : @int = t: ['0'..'9']+ => @(context.Seen(int.Parse(t.ToString())))
			X   : @string = n: Len & ';' & w: ['a'..'z']* => @(n.ToString() + w.ToString())
			              | n: Len & when @(context.Ok()) & w: ['a'..'z']+ => @(w.ToString())
			              | w: ['a'..'z']+ => @(w.ToString())
			parse X as ParseX
			find X as FindX
			""",
			"ParseX", "9ab"
		},

		// A context only read, by a guard and by a construction.
		{
			"a context only read",
			Context + """
			Word  : @string = w: ['a'..'z']+ => @(context.Mode() == 1 ? w.ToString().ToUpperInvariant() : w.ToString())
			Item  : @string = when @(context.Ok()) & w: Word & ';' => @(w)
			Items : @string[] = Item+
			parse Items as ParseItems
			find Items as FindItems
			""",
			"ParseItems", "ab;cd;"
		},

		// A selector handed to a rule as its argument, read after a builder inside that rule.
		{
			"a hook handed as an argument",
			Context + """
			Len  : @int = t: ['0'..'9']+ => @(context.Seen(int.Parse(t.ToString())))
			Text = (?!';' & any)*
			Raw  = any*
			Sel  = switch @(context.Mode()) {
				case 0: Text
				case 1: Raw
			}

			Pick(body) : @string = n: Len & '=' & b: body & ';'? & eof => @(n + "|" + b.ToString())

			Start : @string = v: Pick(Sel) => @(v)
			parse Start as ParseStart
			find Start as FindStart
			""",
			"ParseStart", "9=a;b"
		},

		// A fold whose step records what it read, and a guard in the next step that asks.
		{
			"a fold whose step records",
			Context + """
			N : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))
			E : @int = l: E & '+' & when @(context.Ok()) & r: N => @(context.Seen(r)) | n: N => @(n)
			parse E as ParseE
			find E as FindE
			""",
			"ParseE", "1+9+2"
		},
		{
			"a fold whose step records, read to the end",
			Context + """
			N : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))
			E : @int = l: E & '+' & when @(context.Ok()) & r: N => @(context.Seen(l + r)) | n: N => @(n)
			parse E as ParseE
			find E as FindE
			""",
			"ParseE", "1+2+3+3"
		},

		// The pair read in batches: a recovery with no factory, read a step at a time.
		{
			"a yield in batches",
			Fields + """
			Fields : @string[] = Field* recover Sep
			parse Fields as ParseFields
			parse Fields as ReadFields yield : @string
			""",
			"ReadFields", "9=5;10=ab;cd;"
		},

		// The pair with refused fields before and between, recovered.
		{
			"a refused field before the pair",
			Fields + """
			Fields : @string[] = Field* recover Sep => @("bad:" + parserText.ToString())
			parse Fields as ParseFields
			find Field as FindFields
			""",
			"ParseFields", "x;9=3;10=a;b;"
		},
		{
			"a refused field between the pair",
			Fields + """
			Fields : @string[] = Field* recover Sep => @("bad:" + parserText.ToString())
			parse Fields as ParseFields
			find Field as FindFields
			""",
			"ParseFields", "9=3;x;10=a;b;"
		},
		{
			"a length longer than its data",
			Fields + """
			Fields : @string[] = Field* recover Sep => @("bad:" + parserText.ToString())
			parse Fields as ParseFields
			find Field as FindFields
			""",
			"ParseFields", "9=9;10=ab;"
		},
	};

	/// <summary>A length a selector reads, and a rule that captures it, read where <c>LOOK</c> stands.</summary>
	const string Looked = """
		Len  : @int = t: ['0'..'9']+ => @(context.Seen(int.Parse(t.ToString())))
		Len2 : @int = n: Len & '=' => @(n)
		Text = (?!';' & any)*
		Raw  = any*

		Start : @string = LOOK & ['0'..'9']+ & '=' & body: (switch @(context.Mode()) {
			case 0: Text
			case 1: Raw
		}) & ';'? & eof => @(body.ToString())

		parse Start as ParseStart
		find Start as FindStart
		""";

	/// <summary>
	/// Constructions that throw, where the grammar says they may: the first throws on its first call
	/// only, the second for a five. Either way a reading the parse gives up and takes again does not
	/// run the construction twice, and what it threw is thrown once the reading is accepted.
	/// </summary>
	public static TheoryData<string, string, string> Throwing => new()
	{
		{ "B : @int = t: ['0'..'9'] => @(context.Boom(int.Parse(t.ToString())))", "5a", "first boom" },
		{ "B : @int = t: ['0'..'9'] => @(context.Boom(int.Parse(t.ToString())))", "5b", "first boom" },
		{ "B : @int = t: ['0'..'9'] => @(context.Five(int.Parse(t.ToString())))", "5a", "five" },
		{ "B : @int = t: ['0'..'9'] => @(context.Five(int.Parse(t.ToString())))", "5b", "five" },
		{ "B : @int = t: ['0'..'9'] => @(context.Five(int.Parse(t.ToString())))", "4b", "b4" },
	};

	[Theory]
	[MemberData(nameof(Throwing))]
	public void A_construction_that_throws_is_held_as_the_methods_hold_it(string builder, string wire, string expected)
	{
		var rules = Context + builder + """

			X : @string = n: B & when @(context.Ok()) & 'a' => @("a" + n) | n: B & 'b' => @("b" + n)
			parse X as ParseX
			find X as FindX
			""";

		foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Immediate })
		{
			var compiled = Compile(Unfound(rules), carrier, direct: true, mayThrow: true);

			Assert.Contains(compiled.Plan!.Machines, static one => one.Strategy == ReadingStrategy.Reader);

			var answer = Answer(Host(compiled), "ParseX", wire);

			Assert.Contains(expected, answer, StringComparison.Ordinal);
			Assert.Equal(answer, Answer(Host(Compile(rules, carrier, direct: false, mayThrow: true)), "ParseX", wire));
			Assert.Equal(answer, Answer(Host(Compile(rules, carrier, direct: true, mayThrow: true)), "ParseX", wire));
		}
	}

	/// <summary>
	/// Shapes around the pair: each publication answers on the engine as it does by methods, under the
	/// immediate carrier asked for and left to choose, and the constructions tell the context the same
	/// things in the same order.
	/// </summary>
	[Theory]
	[MemberData(nameof(Shapes))]
	public void The_engine_answers_as_the_methods_do(string shape, string rules, string method, string wire)
	{
		Assert.NotEmpty(shape);

		foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Immediate })
		{
			var methods = Host(Compile(Unfound(rules), carrier, direct: true));
			var engine  = Host(Compile(rules, carrier, direct: false));
			var beside  = Host(Compile(rules, carrier, direct: true));

			foreach (var name in Publications(methods).Prepend(method).Distinct())
			{
				var expected = Answer(methods, name, wire);

				Assert.Equal(expected, Answer(engine, name, wire));
				Assert.Equal(expected, Answer(beside, name, wire));
			}
		}
	}

	/// <summary>
	/// The grammar without its <c>find</c>s: a <c>find</c> beside a parse puts the parse on the engine, and
	/// what the engine answers is held against what the methods answer without one.
	/// </summary>
	static string Unfound(string grammar)
	{
		return string.Join('\n', grammar.Split('\n').Where(static line => !line.TrimStart().StartsWith("find ", StringComparison.Ordinal)));
	}

	static GramCompilation Compile(string grammar, CarrierKind carrier, bool direct, bool mayThrow = false)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName             = "Grammar",
			Carrier               = carrier,
			Direct                = direct,
			ConstructionsMayThrow = mayThrow,
			CSharpScanner         = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

		return compiled;
	}

	/// <summary>The publications over a string a host has, by name.</summary>
	static IEnumerable<string> Publications(Type host)
	{
		return host.GetMethods()
			.Where(static one => one.IsStatic && one.GetParameters() is [{ ParameterType: var input }, { ParameterType.Name: "Pair" }] &&
				input == typeof(string))
			.Select(static one => one.Name)
			.Distinct()
			.Order(StringComparer.Ordinal);
	}

	/// <summary>
	/// What a publication answers: its value, or the type and message of what it threw, and what the
	/// constructions told the context, in the order they ran. A refusal is its type and where: the
	/// methods and the engine say the same place, and may say what they expected there differently,
	/// which is not what this asks.
	/// </summary>
	static string Answer(Type host, string name, string wire)
	{
		var method  = host.GetMethods().Single(one => one.Name == name && one.GetParameters() is [{ ParameterType: var input }, _] &&
			input == typeof(string));
		var context = Activator.CreateInstance(host.GetNestedType("Pair")!)!;
		var log     = context.GetType().GetField("Log")!;
		string answer;

		try
		{
			answer = Show(method.Invoke(null, [wire, context]));
		}
		catch (System.Reflection.TargetInvocationException thrown) when (thrown.InnerException is { } inner)
		{
			answer = Thrown(inner);
		}

		// A lazy answer throws as it is read.
		catch (Exception thrown) when (thrown is FormatException or InvalidOperationException)
		{
			answer = Thrown(thrown);
		}

		return answer + " (log " + log.GetValue(context) + ")";

		static string Thrown(Exception thrown)
		{
			return thrown is FormatException
				? thrown.GetType().Name + thrown.Message[thrown.Message.LastIndexOf(" at ", StringComparison.Ordinal)..]
				: thrown.GetType().Name + ": " + thrown.Message;
		}
	}

	static Type Host(GramCompilation compiled)
	{
		return EmittedCode.Compile(
			compiled.Sources[0].Text,
			declarationMembers: Members,
			sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text)).GetType("Grammar")!;
	}

	static string Read(Type host, string name, string wire)
	{
		var method  = host.GetMethods().Single(one => one.Name == name && one.GetParameters() is [{ ParameterType: var input }, _] &&
			input == typeof(string));
		var context = Activator.CreateInstance(host.GetNestedType("Pair")!)!;
		var answer  = method.Invoke(null, [wire, context]);

		return Show(answer);
	}

	/// <summary>A value as text: a sequence joined, a match by its value (and the matches a find hands back).</summary>
	static string Show(object? value)
	{
		if (value is null or string)
			return (string?)value ?? "<null>";

		if (value is IEnumerable many)
			return string.Join(" | ", many.Cast<object?>().Select(Show));

		return value.GetType().GetProperty("Value") is { } property ? Show(property.GetValue(value)) : value.ToString() ?? "";
	}
}
