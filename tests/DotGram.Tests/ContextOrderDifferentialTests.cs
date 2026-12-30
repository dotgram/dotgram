using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Grammars whose constructions use the context and whose hooks read it, the shipped example among them
/// and others nobody wrote on purpose: the engine answers every publication as the methods do.
/// </summary>
/// <remarks>
/// <para>
/// The example is <c>ScopedExpressionExample</c>, compiled without the carrier it names, so that it is
/// read under the default: a <c>when</c> declares a name, and a construction reads what it was bound
/// to. Each fuzzed grammar is put together from pieces around FIX's length-and-data pair: a tag whose construction
/// may record it or throw (where what it throws is held), a field read by a <c>switch</c>, a <c>when</c> or neither, whose construction may
/// record a length, a rule capturing the tag read where nothing builds it (a lookahead, a call nothing
/// captures) before the field, a repetition that may recover, and publications beside the parse that may
/// put it on the engine. It is compiled under the default carrier, with what constructions throw held or
/// not: by methods, without the publications that would put it on the engine, and on the engine alone.
/// Every publication over a string is read over inputs made of lengths, data holding the separator, plain
/// fields and broken ones. The answers, values or what was thrown, and, where a hook reads the context,
/// what the constructions told it in the order they ran, must be the same.
/// </para>
/// <para>
/// Seeded, so a failure is a failure again tomorrow, and the seed, the grammar and the input are in
/// the message.
/// </para>
/// </remarks>
public sealed class ContextOrderDifferentialTests
{
	const string Members = """
		public sealed class Pair
		{
			int _expected;
			int _last = -1;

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

			public int Checked(int n)
			{
				Log.Append("checked" + n + ",");

				if (n == 3)
					throw new System.InvalidOperationException("three");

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

	public static TheoryData<string> Programs => new()
	{
		"let x = 2; let y = x + 3; y * x",
		"y + 1",
		"let x = 1; x + x * x",
		"let a = 2; let b = a * a; (a + b) * b",
		"let x = 2; let x = 3; x",
		"let x = y; 1",
		"let x = 2 x",
		"",
	};

	[Theory]
	[MemberData(nameof(Programs))]
	public void The_scoped_expression_example_reads_alike_on_the_engine(string program)
	{
		var file    = File.ReadAllText(Path.Combine(CarrierDifferentialTests.Examples, "Languages", "ScopedExpressionExample.cs"))
			.Replace(", Carrier = GramCarrier.Deferred)]", ")]", StringComparison.Ordinal);
		var answers = new List<string>();

		foreach (var direct in new[] { true, false })
		{
			var compiled = GramCompiler.Compile(CarrierDifferentialTests.GrammarOf(file), new GramCompilerOptions
			{
				ClassName     = "Scoped",
				Namespace     = "DotGram.Examples.Languages",
				Carrier       = CarrierKind.Auto,
				Direct        = direct,
				CSharpScanner = RoslynCSharpScanner.Instance,
			});

			Assert.DoesNotContain(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error);

			var assembly = CarrierDifferentialTests.CompileShipped(Assert.Single(compiled.Sources).Text, file);
			var explain  = assembly.GetType("DotGram.Examples.Languages.Scoped")!.GetMethod("Explain")!;

			answers.Add((string)explain.Invoke(null, [program])!);
		}

		// The methods say a refusal by the rule, the engine as it found it until it does too: the value, or where the
		// program was refused, is what the two are held to.
		var answered = answers
			.Select(one => one.StartsWith(program + " = ", StringComparison.Ordinal) ? one : one[one.LastIndexOf(" at ", StringComparison.Ordinal)..])
			.ToList();

		Assert.Equal(answered[0], answered[1]);
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void The_engine_answers_as_the_methods_do(int seed)
	{
		var random = new Random(seed);

		for (var round = 0; round < 4; round++)
		{
			// A find beside the parse puts the parse on the engine: the methods are read without one.
			var mayThrow = random.Next(2) == 0;
			var grammar  = Grammar(random, mayThrow);
			var methods  = Host(string.Join('\n', grammar.Split('\n').Where(static line => !line.StartsWith("find ", StringComparison.Ordinal))), direct: true, mayThrow);
			var engine   = Host(grammar, direct: false, mayThrow);
			var names    = Publications(methods);

			// What the constructions told the context is asked only where a hook reads it: without one, the
			// engine builds after the parse is accepted, and the methods also for readings given up (GRAM5012).
			var hooked = grammar.Contains("switch @(context", StringComparison.Ordinal) || grammar.Contains("when @(context", StringComparison.Ordinal);

			for (var input = 0; input < 16; input++)
			{
				var wire = Wire(random);

				foreach (var name in names)
				{
					var expected = Answer(methods, name, wire, hooked);
					var actual   = Answer(engine, name, wire, hooked);
					var said     = $"seed {seed}, round {round}, may throw {mayThrow}, {name}(\"{wire}\")\n" +
						$"methods: {expected.Answer} (log {expected.Log})\nengine:  {actual.Answer} (log {actual.Log})\n\n--- grammar ---\n{grammar}";

					Assert.True(expected.Answer == actual.Answer, said);

					// The immediate carrier promises no number of runs, and the methods may run a construction again
					// where they read a rule again; the engine runs none the methods do not, nor in another order,
					// and leaves out none of what they ran, only a run of it again.
					var ran  = expected.Log.Split(',');
					var told = actual.Log.Split(',');
					var at   = 0;

					foreach (var one in told)
					{
						while (at < ran.Length && ran[at] != one)
							at++;

						Assert.True(at < ran.Length, said);

						at++;
					}

					Assert.True(ran.All(told.Contains), said);
				}
			}
		}
	}

	/// <summary>
	/// A grammar put together from the pieces, each taken or left at random: a construction that throws
	/// only where what it throws is held, since one let out of a reading given up is the immediate
	/// carrier's own (GRAM5012).
	/// </summary>
	static string Grammar(Random random, bool mayThrow)
	{
		var text = new StringBuilder();

		text.Append("context : @Pair\n\n");
		text.Append("Sep  = ';'\n");
		text.Append("Text = (?!Sep & any)+\n");
		text.Append("Raw  = (?!'.' & any)*\n");
		text.Append("Size : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))\n");

		// The tag's construction may record what it read, which a `when` or a mode asks about, and may
		// throw for a three.
		text.Append(random.Next(mayThrow ? 3 : 2) switch
		{
			0 => "Tag : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))\n",
			1 => "Tag : @int = t: ['0'..'9']+ => @(context.Seen(int.Parse(t.ToString())))\n",
			_ => "Tag : @int = t: ['0'..'9']+ => @(context.Checked(int.Parse(t.ToString())))\n",
		});

		// A rule that captures the tag, read where nothing builds it: in a lookahead, or by a call nothing captures.
		text.Append("Lead : @int = n: Tag & '=' => @(n)\n");
		text.Append("Mark : @int = n: Tag & '#' => @(n)\n");

		var lead = random.Next(5) switch
		{
			0 => "?=Lead & ",
			1 => "?!(Lead & 'x') & ",
			2 => "(Mark & Sep)? & ",
			_ => "",
		};

		var body = random.Next(4) switch
		{
			0 => "switch @(context.Kind(tag)) {\n\t\tcase 0: Text\n\t\tcase 1: Size\n\t\tcase 2: @ReadData\n\t}",
			1 => "switch @(context.Mode()) {\n\t\tcase 0: Text\n\t\tcase 1: Raw\n\t}",
			2 => "when @(context.Ok()) & Text",
			_ => "Text",
		};

		// The field's construction may record a length, which the selector of the next one reads.
		var built = random.Next(3) == 0 ? "@(tag + \"=\" + wire.ToString())" : "@(context.Built(tag, wire.ToString()))";

		text.Append("\nField : @string =\n");
		text.Append($"\t{lead}wire: (tag: Tag & '=' & {body}) & (Sep | eof) => {built}\n");

		if (random.Next(3) == 0)
			text.Append("\t| 'x' & w: Text & (Sep | eof) => @(\"x\" + w.ToString())\n");

		var repeat  = random.Next(2) == 0 ? "Field*" : "Field+";
		var recover = random.Next(3) switch
		{
			0 => "",
			1 => " recover Sep",
			_ => " recover Sep => @(\"bad:\" + parserText.ToString())",
		};

		text.Append($"\nFields : @string[] = {repeat}{recover}\n\n");
		text.Append("parse Fields as ParseFields\n");

		if (random.Next(3) == 0)
			text.Append("find Field as FindFields\n");

		// A find of a repetition that may match nothing is not one the generator writes.
		if (repeat == "Field+" && random.Next(3) == 0)
			text.Append("find Fields as FindRuns\n");

		if (recover.Length > 0 && random.Next(2) == 0)
			text.Append("parse Fields as ReadFields yield : @string\n");

		return text.ToString();
	}

	/// <summary>An input of a few fields: lengths, data holding the separator, plain fields and broken ones.</summary>
	static string Wire(Random random)
	{
		var fields = new List<string>();
		var count  = random.Next(1, 6);

		for (var at = 0; at < count; at++)
		{
			fields.Add(random.Next(7) switch
			{
				0 or 1 => "9=" + random.Next(5),
				2      => "10=" + Piece(random),
				3      => random.Next(1, 4) + "=" + Piece(random),
				4      => "x" + Piece(random),
				5      => (random.Next(2) == 0 ? "9" : "3") + "#",
				_      => Piece(random),
			});
		}

		return string.Join(";", fields) + (random.Next(2) == 0 ? ";" : "");
	}

	static string Piece(Random random)
	{
		const string alphabet = "ab;9=.";

		var piece = new char[random.Next(0, 5)];

		for (var at = 0; at < piece.Length; at++)
			piece[at] = alphabet[random.Next(alphabet.Length)];

		return new string(piece);
	}

	static Type Host(string grammar, bool direct, bool mayThrow)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName             = "Grammar",
			Carrier               = CarrierKind.Auto,
			Direct                = direct,
			ConstructionsMayThrow = mayThrow,
			CSharpScanner         = RoslynCSharpScanner.Instance,
		});

		Assert.False(
			compiled.Diagnostics.Any(static one => one.Severity == GramSeverity.Error),
			string.Join("\n", compiled.Diagnostics.Select(static one => one.ToString())) + "\n\n--- grammar ---\n" + grammar);

		return EmittedCode.Compile(
			compiled.Sources[0].Text,
			declarationMembers: Members,
			sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text)).GetType("Grammar")!;
	}

	/// <summary>The publications over a string a host has, by name.</summary>
	static List<string> Publications(Type host)
	{
		return host.GetMethods()
			.Where(static one => one.IsStatic && one.GetParameters() is [{ ParameterType: var input }, { ParameterType.Name: "Pair" }] &&
				input == typeof(string))
			.Select(static one => one.Name)
			.Distinct()
			.Order(StringComparer.Ordinal)
			.ToList();
	}

	/// <summary>
	/// What a publication answers: its value, or the type and message of what it threw, and, where
	/// <paramref name="logged"/>, what the constructions told the context, in the order they ran.
	/// </summary>
	/// <remarks>
	/// Not of a refused input, thrown or answered with null: the methods may read one again to say what they expected, and run the
	/// constructions on its prefix again, which the immediate carrier does not promise either way.
	/// </remarks>
	static (string Answer, string Log) Answer(Type host, string name, string wire, bool logged)
	{
		var method  = host.GetMethods().Single(one => one.Name == name && one.GetParameters() is [{ ParameterType: var input }, _] &&
			input == typeof(string));
		var context = Activator.CreateInstance(host.GetNestedType("Pair")!)!;
		string answer;

		try
		{
			answer = Show(method.Invoke(null, [wire, context]));
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is { } inner)
		{
			answer = Refused(inner);
		}

		if (!logged || answer == "<null>" || answer.Contains(nameof(FormatException), StringComparison.Ordinal))
			return (answer, "");

		return (answer, context.GetType().GetField("Log")!.GetValue(context)!.ToString()!);
	}

	/// <summary>
	/// What was thrown, by its type and where: the methods and the engine say the same place, and may
	/// list what they expected there differently, which is not what this asks.
	/// </summary>
	static string Refused(Exception thrown)
	{
		var at = thrown.Message.LastIndexOf(" at ", StringComparison.Ordinal);

		return thrown.GetType().Name + (at < 0 ? ": " + thrown.Message : thrown.Message[at..]);
	}

	/// <summary>A value as text: a sequence joined, a match by its value, and so the matches a find hands back.</summary>
	static string Show(object? value)
	{
		if (value is null or string)
			return (string?)value ?? "<null>";

		if (value is IEnumerable many)
		{
			var shown = new List<string>();

			// A lazy result read here, so that what it throws part way is part of the answer.
			try
			{
				foreach (var one in many)
					shown.Add(Show(one));
			}
			catch (Exception thrown) when (thrown is FormatException or InvalidOperationException)
			{
				shown.Add(Refused(thrown));
			}

			return "[" + string.Join(" | ", shown) + "]";
		}

		return value.GetType().GetProperty("Value") is { } property ? Show(property.GetValue(value)) : value.ToString() ?? "";
	}
}
