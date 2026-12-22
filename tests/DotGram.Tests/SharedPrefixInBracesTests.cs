using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Inside braces a shared leading operand is shared only where it has one reading whatever follows
/// the group, because the group keeps the first reading of its contents and sharing the operand
/// changes which reading comes first.
/// </summary>
/// <remarks>
/// <para>
/// <c>{ A &amp; ?!'q' | A &amp; 'q' } &amp; 'z'</c> with <c>A = 'a'*</c> on <c>aqz</c>: as written, the
/// first alternative gives the <c>a</c> back so that <c>?!'q'</c> holds, the group succeeds having
/// read nothing, keeps that, and <c>'z'</c> fails — refused (§3.2: later failure cannot reopen
/// choices made inside the group). With the operand shared, <c>A</c> reads <c>a</c>, the second
/// tail reads <c>q</c>, and the text is accepted. The proof that let the fold through was asked
/// against what follows the group, where only one reading of <c>A</c> can go on; the group never
/// asks what follows it.
/// </para>
/// <para>
/// Every grammar here is held against a twin whose later alternatives call an equal but separate
/// rule, which the fold cannot share (it compares calls by the rule they call): the twin is the
/// grammar as written, read by the same compiler, and the two must agree on every text of the
/// sweep — verdict, value and where a refusal stands — on every reader and carrier.
/// </para>
/// </remarks>
public sealed class SharedPrefixInBracesTests
{
	public sealed record Case(string Grammar, string Twin, string Alphabet, int Longest, bool Declined);

	static readonly Dictionary<string, Case> Cases = new()
	{
		// The braces directly around the choice.
		["Look"] = new(
			"Start = { A & ?!'q' | A & 'q' } & 'z' & eof\nA = 'a'*\nparse Start\n",
			"Start = { A & ?!'q' | Twin & 'q' } & 'z' & eof\nA = 'a'*\nTwin = 'a'*\nparse Start\n",
			"aqz", 7, Declined: true),

		// Nothing but the end after the group.
		["End"] = new(
			"Start = { A & ?!'q' | A & 'q' } & eof\nA = 'a'*\nparse Start\n",
			"Start = { A & ?!'q' | Twin & 'q' } & eof\nA = 'a'*\nTwin = 'a'*\nparse Start\n",
			"aq", 9, Declined: true),

		// What it looks like in a grammar: a name that is not braced gives back.
		["Name"] = new(
			"Start = { Name & ?!'(' | Name & '(' & ')' } & ';' & eof\nName = ['a'..'b']+\nparse Start\n",
			"Start = { Name & ?!'(' | Twin & '(' & ')' } & ';' & eof\nName = ['a'..'b']+\nTwin = ['a'..'b']+\nparse Start\n",
			"ab();", 5, Declined: true),

		// The choice in a rule the group calls, which is also called where nothing is braced.
		["Called"] = new(
			"Start = { B } & 'z' & eof | 'y' & B & 'z' & eof\nB = A & ?!'q' | A & 'q'\nA = 'a'*\nparse Start\n",
			"Start = { B } & 'z' & eof | 'y' & B & 'z' & eof\nB = A & ?!'q' | Twin & 'q'\nA = 'a'*\nTwin = 'a'*\nparse Start\n",
			"aqyz", 6, Declined: true),

		// The call followed by a part that may read nothing, which still lets the rule end the group.
		["Optional"] = new(
			"Start = { B & 'y'? } & 'z' & eof\nB = A & ?!'q' | A & 'q'\nA = 'a'*\nparse Start\n",
			"Start = { B & 'y'? } & 'z' & eof\nB = A & ?!'q' | Twin & 'q'\nA = 'a'*\nTwin = 'a'*\nparse Start\n",
			"aqyz", 6, Declined: true),

		// One group inside another.
		["Nested"] = new(
			"Start = { 'y'? & { A & ?!'q' | A & 'q' } } & 'z' & eof\nA = 'a'*\nparse Start\n",
			"Start = { 'y'? & { A & ?!'q' | Twin & 'q' } } & 'z' & eof\nA = 'a'*\nTwin = 'a'*\nparse Start\n",
			"aqyz", 6, Declined: true),

		// A value built over the group's reading, with what follows the group unable to begin
		// with the operand.
		["Value"] = new(
			"Start : @string = b: G & T & eof => @(b)\nG = { B }\nB = A & ?!'q' | A & 'q'\nA = 'a'*\nT = ('q' | 'z')*\nparse Start\n",
			"Start : @string = b: G & T & eof => @(b)\nG = { B }\nB = A & ?!'q' | Twin & 'q'\nA = 'a'*\nTwin = 'a'*\nT = ('q' | 'z')*\nparse Start\n",
			"aqz", 6, Declined: true),

		// Without the braces the proof against what follows is the right one, and the operand
		// is still shared.
		["Unbraced"] = new(
			"Start = (A & ?!'q' | A & 'q') & 'z' & eof\nA = 'a'*\nparse Start\n",
			"Start = (A & ?!'q' | Twin & 'q') & 'z' & eof\nA = 'a'*\nTwin = 'a'*\nparse Start\n",
			"aqz", 7, Declined: false),

		// Inside braces an operand with one reading whatever follows is still shared.
		["OneReading"] = new(
			"Start = { Word & 'x' | Word & 'y' } & 'z' & eof\nWord = \"ab\"\nparse Start\n",
			"Start = { Word & 'x' | Twin & 'y' } & 'z' & eof\nWord = \"ab\"\nTwin = \"ab\"\nparse Start\n",
			"abxyz", 5, Declined: false),
	};

	public static TheoryData<string, string> Configurations()
	{
		var data = new TheoryData<string, string>();

		foreach (var name in Cases.Keys)
			foreach (var reader in new[] { "methods/immediate", "methods/deferred", "engine" })
				data.Add(name, reader);

		return data;
	}

	[Theory]
	[MemberData(nameof(Configurations))]
	public void The_grammar_reads_every_text_as_its_twin_does(string name, string reader)
	{
		var one = Cases[name];

		var (grammar, said) = Build(one.Grammar, reader);
		var (twin, _)       = Build(one.Twin,    reader);

		Assert.Equal(one.Declined, said.Contains("GRAM4016"));

		foreach (var input in Texts(one.Alphabet, one.Longest))
			Assert.Equal(Answer(twin, input), Answer(grammar, input));
	}

	/// <summary>The outcomes the grammars mean, stated by hand rather than by a twin.</summary>
	[Theory]
	[InlineData("Look", "aqz",   false)]
	[InlineData("Look", "aaqz",  false)]
	[InlineData("Look", "az",    true)]
	[InlineData("End",  "aq",    false)]
	[InlineData("End",  "aa",    true)]
	[InlineData("Name", "ab();", false)]
	[InlineData("Name", "a();",  true)]
	[InlineData("Name", "ab;",   true)]
	public void The_group_keeps_its_first_reading(string name, string input, bool accepted)
	{
		foreach (var reader in new[] { "methods/immediate", "methods/deferred", "engine" })
			Assert.Equal(accepted, EmittedCode.Match(Build(Cases[name].Grammar, reader).Assembly, "Probe", "TryParseStart", input).IsSuccess);
	}

	/// <summary>The fold, declined, says so where it said nothing before.</summary>
	[Fact]
	public void The_declined_operand_is_reported()
	{
		var said = GramCompiler
			.Compile(Cases["Name"].Grammar, new GramCompilerOptions
			{
				ClassName     = "Probe",
				CSharpScanner = RoslynCSharpScanner.Instance,
			})
			.Diagnostics
			.Where(static one => one.Id == "GRAM4016")
			.ToArray();

		var one = Assert.Single(said);

		Assert.Contains("2 alternatives of 'Start'", one.Message, StringComparison.Ordinal);
		Assert.Equal(GramSeverity.Warning, one.Severity);
	}

	static (Assembly Assembly, string[] Said) Build(string grammar, string reader)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = reader != "engine",
			Carrier        = reader == "methods/immediate" ? CarrierKind.Immediate : CarrierKind.Deferred,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics, "GRAM4016");

		var assembly = EmittedCode.Compile(
			result.Sources[0].Text,
			"Probe",
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		return (assembly, [.. result.Diagnostics.Select(static one => one.Id)]);
	}

	static (bool IsSuccess, object? Value, long Position, string Input) Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Probe", "TryParseStart", input);

		return (match.IsSuccess, match.IsSuccess ? match.Value?.ToString() : null, match.IsSuccess ? -1 : match.Position, input);
	}

	static IEnumerable<string> Texts(string alphabet, int longest)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var length = 1; length <= longest; length++)
		{
			level = [.. level.SelectMany(prefix => alphabet.Select(letter => prefix + letter))];

			foreach (var text in level)
				yield return text;
		}
	}
}
