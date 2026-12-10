using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A name read by a run that gives characters back, before a word literal under <c>wordboundary</c>:
/// what the literal begins with overlaps the run's class, but the literal refuses where a word
/// character stands before it, and a character given back always leaves one there. Every answer is
/// the reference interpreter's, and a long name refused at its end is read in steps linear in its
/// length.
/// </summary>
/// <remarks>
/// <para>
/// The shape is the grammar of grammars' rule: <c>Name &amp; ("on" &amp; "fail" &amp; String)? &amp; '='</c>.
/// Before it was settled a rule name read again at every place a reference before it gave back to
/// was itself given back one character at a time, and <c>A = aaa… !</c> took the square of its
/// length to refuse.
/// </para>
/// <para>
/// Two rows hold where the character before a give-back is not one the literal refuses after: a name
/// that may end in a digit, and a name whose run may take no turn after a digit. There the literal
/// can begin where the name gave back to, and the run keeps its ways back.
/// </para>
/// </remarks>
public sealed partial class WordBehindRunTests
{
	/// <inheritdoc cref="AnsweredAlike"/>
	/// <remarks>Two hundred random inputs a row beside those given; DotGram.Tests.Slow reads fifteen hundred.</remarks>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_without_the_proof_and_as_the_reference_answers_it(string name)
	{
		AnsweredAlike(name, randomCount: 200);
	}

	/// <summary>
	/// A long name refused at its end, after a rule whose own name can be read from every place the
	/// reference before it gives back to: read in as many rule entries as it has characters, where the
	/// character before a give-back is one the keyword refuses after.
	/// </summary>
	[Theory]
	[MemberData(nameof(Settled))]
	public void A_long_reference_refused_at_its_end_is_read_in_steps_linear_in_its_length(string name)
	{
		var row    = Rows.Single(one => one.Name == name);
		var parser = EmittedCode.Compile(Source(row.Grammar + "\nparse Start\n", direct: true, counts: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var rows   = new List<string>();
		var growth = new List<double>();

		long? last = null;

		foreach (var n in new[] { 128, 256, 512, 1024 })
		{
			var entries = Entries(parser, "a = " + new string('a', n) + " !");

			rows.Add($"n={n}: {entries} entries");

			if (last is { } previous)
				growth.Add((double)entries / previous);

			last = entries;
		}

		TestContext.Current.SendDiagnosticMessage($"{name}: " + string.Join("; ", rows));

		Assert.True(growth.All(static ratio => ratio <= 2.3), $"{name}: entries grew more than linearly: " + string.Join("; ", rows));
	}
}
