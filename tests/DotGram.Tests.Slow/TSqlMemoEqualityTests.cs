using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The T-SQL parser, the largest grammar, reads its corpus to the same answers under every memo it can be
/// compiled with as without the memo: the memo of failures under each value of the positional follow, the memo of
/// units on the tape and on the immediate carrier, and the units beside what a rule read inside a look.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why one test.</b> Each pair is the claim of its own class — <see cref="FailureMemoEqualityTests"/>,
/// <see cref="MemoUnitEqualityTests"/>, <see cref="LookMemoTests"/> — which hold the smaller grammars apart. Over
/// T-SQL the six were the same reading of the same corpus, each with its own compilations and its own pass. Here
/// every parser is compiled once, the corpus is read once, and a parser the pairs share — the one with no memo, on
/// the tape with the follow off, and on the immediate carrier — answers each question once for all of them.
/// </para>
/// <para>
/// <b>What is read.</b> What <see cref="MemoUnitEqualityTests.Planned"/> plans for T-SQL: every statement of the
/// corpus, every sixteenth through every publication, and the nests of brackets the memos are for; each whole, cut
/// short at a random place, from a place and in a window. One plan, seeded, for every pair.
/// </para>
/// </remarks>
public sealed class TSqlMemoEqualityTests(ITestOutputHelper output)
{
	[Fact]
	public void The_TSql_parser_reads_its_corpus_the_same_under_every_memo_as_with_none()
	{
		const string grammar = SqlVariants.TransactSql;

		(string Label, Func<Type> With, Func<Type> Without)[] asked =
		[
			("failures, follow off: ",            () => SqlVariants.Parser(grammar, "off",   memo: true),                                                () => SqlVariants.Parser(grammar, "off",   memo: false)),
			("failures, follow true: ",           () => SqlVariants.Parser(grammar, "true",  memo: true),                                                () => SqlVariants.Parser(grammar, "true",  memo: false)),
			("failures, follow split: ",          () => SqlVariants.Parser(grammar, "split", memo: true),                                                () => SqlVariants.Parser(grammar, "split", memo: false)),
			("units, deferred: ",                 () => SqlVariants.Parser(grammar, "off", memo: true, counts: false, immediate: false, units: 0),        () => SqlVariants.Parser(grammar, "off", memo: false, counts: false, immediate: false)),
			("units, immediate: ",                () => SqlVariants.Parser(grammar, "off", memo: true, counts: false, immediate: true, units: 0),         () => SqlVariants.Parser(grammar, "off", memo: false, counts: false, immediate: true)),
			("while looking, immediate: ",        () => SqlVariants.Parser(grammar, "off", memo: true, counts: false, immediate: true, looking: true),    () => SqlVariants.Parser(grammar, "off", memo: false, counts: false, immediate: true)),
		];

		// Every variant at once: each is a compilation of the largest grammar, and the variants share nothing but the four with no memo.
		Parallel.ForEach(asked.SelectMany(static one => new[] { one.With, one.Without }), static compile => compile());

		var pairs = asked.Select(static one => (one.Label, With: one.With(), Without: one.Without())).ToList();
		var plan  = MemoUnitEqualityTests.Planned(grammar, FailureMemoEqualityTests.Publications(pairs[0].With), new Random(grammar.Length * 7919));

		var (count, wrong) = FailureMemoEqualityTests.Read(pairs, plan);

		output.WriteLine($"T-SQL, {pairs.Count} memos against none, {pairs.Select(static one => one.With).Concat(pairs.Select(static one => one.Without)).Distinct().Count()} parsers: {count:N0} answers compared, {wrong.Count} different.");

		foreach (var (label, _, _) in pairs)
			output.WriteLine($"  {label}{wrong.Count(one => one.StartsWith(label, StringComparison.Ordinal))} different");

		Assert.True(count >= 50_000 * pairs.Count, $"T-SQL: only {count} answers were compared.");
		Assert.True(wrong.Count == 0, $"T-SQL: of {count} answers, these differ:\n" + string.Join("\n", wrong.Take(20)));
	}
}
