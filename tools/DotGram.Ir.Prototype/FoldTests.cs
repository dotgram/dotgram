using System;
using System.Globalization;
using System.Text;

using DotGram.Grammar.Ir;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// Rules that come back to themselves on their left, lowered: a fold reads its bases and then a loop over
/// its tails, each tail handed the value so far; a rule written with binding powers is read at a strength,
/// tries an operator only at a strength it may take, and keeps the strength its last operand was read at
/// as the ceiling of the turns after it. Held to the generated C# parser: what is built, where a text is
/// refused, the sets said there, and the words.
/// </summary>
public sealed class FoldTests(ITestOutputHelper output)
{
	public static TheoryData<string> Folding()
	{
		return ["Folded", "Climbing", "ClimbingLoose", "Calculator"];
	}

	static Cases.Fixture Fixture(string name)
	{
		return name switch
		{
			"Folded"        => new(Grammars.Folded, typeof(FoldedParser), "ParseSum"),
			"Climbing"      => new(Grammars.Climbing, typeof(ClimbingParser), "ParseWhole"),
			"ClimbingLoose" => new(Grammars.Climbing, typeof(ClimbingParser), "ParseLoose"),
			"Calculator"    => new(Grammars.Calculator, typeof(CalculatorParser), "ParseWhole"),
			_               => throw new ArgumentOutOfRangeException(nameof(name)),
		};
	}

	/// <summary>The texts read: hand-written ones, every expression of a few operands the grammar's operators make, and each with one character taken out.</summary>
	static List<string> Inputs(string name)
	{
		var operators = name == "Folded" ? new[] { "+", "-", "*" } : ["+", "-", "*", "/", "^"];
		var texts     = new HashSet<string>(StringComparer.Ordinal)
		{
			"", "1", "12", "(1)", "((1))", "1+", "+1", "1++2", "(1", "1)", "()", "1 + 2", " 1", "1 ", "1+(2*3)", "x",
		};

		if (name != "Folded")
			texts.UnionWith(["-1", "--1", "-2^2", "2^-1", "2^3^2", "1-2-3", "8/4/2", "1+2*3^4^5-(6/7)", "-(1+2)*3", "1 * - 2", "1 ^ 2 + 3 x", "2^3 ^", "(1^0^4)^1/"]);

		// Every expression of up to four operands, each operator between them, and some with parentheses.
		var operands = new List<string> { "1" };

		for (var count = 2; count <= 4; count++)
		{
			var longer = new List<string>();

			foreach (var left in operands)
				foreach (var op in operators)
					longer.Add(left + op + count.ToString(CultureInfo.InvariantCulture));

			operands = longer;
			texts.UnionWith(longer);
		}

		foreach (var one in operands.Where(static (_, i) => i % 7 == 0).ToList())
			texts.Add("(" + one[..^2] + ")" + one[^2..]);

		// Read without braces, an expression is followed by what can fail after it.
		if (name == "ClimbingLoose")
			texts.UnionWith([.. texts.Select(static text => text + ";")]);

		var inputs = texts.Order(StringComparer.Ordinal).ToList();

		foreach (var text in inputs.Where(static one => one.Length is > 1 and <= 12).ToList())
			for (var at = 0; at < text.Length; at++)
				if (texts.Add(text.Remove(at, 1)))
					inputs.Add(text.Remove(at, 1));

		return inputs;
	}

	[Theory]
	[MemberData(nameof(Folding))]
	public void TheTreeIsWholeAndSound(string name)
	{
		var program = Reading.Program(Fixture(name).Grammar, new IrLowering.Options(AsRecorded: true));

		Assert.Empty(program.UnsupportedKinds);
		Assert.All(program.Functions, static function => Assert.True(function.Complete, function.Name));
		Assert.Empty(IrVerifier.Faults(program));
	}

	/// <summary>Read as a published parse reads, with every construction built: the same verdict, the same place and the same value as the generated parser.</summary>
	[Theory]
	[MemberData(nameof(Folding))]
	public void TheTreeBuildsWhatTheGeneratedParserBuilds(string name)
	{
		var fixture = Fixture(name);
		var program = Reading.Program(fixture.Grammar, new IrLowering.Options(AsRecorded: true));
		var apart   = new List<string>();
		var read    = 0;

		foreach (var input in Inputs(name))
		{
			var (theirs, theirLog, _) = Reading.Generated(fixture.Parser, fixture.Entry, input);
			var host                  = new RecordingHost();
			var ours                  = new IrEvaluator(program, host) { Resumes = true }.Parse(fixture.Entry, input);

			read++;

			if (theirs.Line != ours.Line)
				apart.Add($"{Twin.Quoted(input)}: the parser {theirs.Line}, the tree {ours.Line}");
			else if (theirs.Accepted && !theirLog.SequenceEqual(host.Log))
				apart.Add($"{Twin.Quoted(input)}: the parser built {string.Join(" ", theirLog)}, the tree {string.Join(" ", host.Log)}");
		}

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"read {read}, apart {apart.Count}"));

		Assert.True(apart.Count == 0, string.Join("\n", apart.Take(30)));
	}

	/// <summary>
	/// Every refusal said as the generated parser says it: the sets in their order, and the words. But for the
	/// calculator with its spacing, whose operators stand after the spacing each tail begins with: the reader
	/// tells them apart by the item past that seam and says them as one set where none begins, which the tree
	/// does not lower (a choice dispatched past the seam is read in order, each operator saying itself). Those
	/// refusals are counted, and held to stand at the same place and name the same items.
	/// </summary>
	[Theory]
	[MemberData(nameof(Folding))]
	public void EveryRefusalIsSaidAsTheGeneratedParserSaysIt(string name)
	{
		var fixture = Fixture(name);
		var program = Reading.Program(fixture.Grammar, new IrLowering.Options(AsRecorded: true));
		var rule    = Graphs.Of(fixture.Grammar).Publications.First(one => one.MethodName == fixture.Entry).Rule.Name;
		var apart   = new List<string>();
		var refused = 0;
		var seam    = 0;

		foreach (var input in Inputs(name))
		{
			var (theirs, _, error) = Reading.Generated(fixture.Parser, fixture.Entry, input);

			if (theirs.Accepted)
				continue;

			var (first, tied, _) = RecordSiteParityTests.Theirs(fixture.Parser, fixture.Entry, input);
			var ours             = new IrEvaluator(program, new RecordingHost()).ParseQuietlyFirst(fixture.Entry, input).Outcome;

			refused++;

			var kept = RecordSiteParityTests.Kept(first, tied).ToString();
			var said = new RecordSiteParityTests.Sets([.. ours.SaidSets.Select(index => new[] { RecorderContractTests.Set(program, index) })]).ToString();

			if (name == "Calculator" && !ours.Accepted && ours.Position == theirs.Position && kept != said &&
				Items(first, tied).SetEquals(ours.SaidSets.SelectMany(index => program.ExpectedItems[index])))
			{
				seam++;

				continue;
			}

			if (ours.Accepted || ours.Position != theirs.Position || kept != said)
			{
				apart.Add($"{Twin.Quoted(input)}: the parser at {theirs.Position} lists {kept}, the tree {(ours.Accepted ? "reads it" : "at " + ours.Position.ToString(CultureInfo.InvariantCulture) + " lists " + said)}");

				continue;
			}

			var message = Messages.Of(Messages.Sets(program, ours), Messages.Otherwise(rule, ours.Position, input.Length));

			if (message != error)
				apart.Add($"{Twin.Quoted(input)}: the parser says {Twin.Quoted(error ?? "null")}, the tree {Twin.Quoted(message)}");
		}

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"refused {refused}, past the seam {seam}, apart {apart.Count}"));

		Assert.True(refused > 100, "refused " + refused);
		Assert.True(apart.Count == 0, string.Join("\n", apart.Take(30)));
	}

	/// <summary>
	/// The same programs printed — in TypeScript, calling the language and as machines with explicit frames, and in
	/// C — read every text as the evaluator does: what is built where it is read, and where it is refused, the place,
	/// the sets in their order and, in TypeScript, the words.
	/// </summary>
	[Theory]
	[MemberData(nameof(Folding))]
	public void ThePrintedParsersReadAsTheEvaluator(string name)
	{
		var fixture  = Fixture(name);
		var program  = Reading.Program(fixture.Grammar, new IrLowering.Options(AsRecorded: true));
		var rule     = Graphs.Of(fixture.Grammar).Publications.First(one => one.MethodName == fixture.Entry).Rule.Name;
		var inputs   = Inputs(name);
		var outcomes = inputs.Select(input => new IrEvaluator(program, new RecordingHost()).ParseQuietlyFirst(fixture.Entry, input).Outcome).ToList();
		var apart    = new List<string>();
		var title    = "Fold-" + name;

		foreach (var (target, answers) in new[]
		{
			("TypeScript",             Slices.TypeScript(title, program, fixture.Entry, inputs, frames: SliceFrames.None, said: true, messageOf: rule)),
			("TypeScript recursive",   Slices.TypeScript(title, program, fixture.Entry, inputs, frames: SliceFrames.Recursive, said: true)),
			("TypeScript in machines", Slices.TypeScript(title, program, fixture.Entry, inputs, frames: SliceFrames.All, said: true)),
			("C",                      Slices.InC(title, program, fixture.Entry, inputs, said: true)),
		})
		{
			Assert.Equal(inputs.Count, answers.Count);

			for (var i = 0; i < inputs.Count && apart.Count < 30; i++)
			{
				var ours     = outcomes[i];
				var expected = ours.Accepted
					? ours.Line
					: "R " + ours.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", ours.SaidSets.Select(index => RecorderContractTests.Set(program, index)));
				var printed  = answers[i].Head.StartsWith('A') ? answers[i].Head : RecorderContractTests.Printed(program, answers[i]);

				if (printed != expected)
					apart.Add($"{Twin.Quoted(inputs[i])} in {target}: {printed}, the evaluator {expected}");
				else if (!ours.Accepted && answers[i].Message is { } words &&
					words != Messages.Of(Messages.Sets(program, ours), Messages.Otherwise(rule, ours.Position, inputs[i].Length)))
					apart.Add($"{Twin.Quoted(inputs[i])} in {target} says {Twin.Quoted(words)}");
			}
		}

		Assert.True(apart.Count == 0, string.Join("\n", apart));
	}

	/// <summary>
	/// The ceiling is what keeps a refusal polynomial: after an operand that took its operators, a turn may not take
	/// one the operand gave back, which would read the same text grouped the other way. Without it each operator an
	/// operand gives back is a second reading, and a refusal after n of them costs two to the n (the evaluator passes
	/// ten million steps at 16). With it the refusal costs the square of its length — as the generated parser's does
	/// on the same texts (98, 379, 965, 3,550 ms at 1,000 to 8,000 operators): a publication without braces around
	/// the expression gives every operator back once for each that follows it. Counted in the evaluator's steps at
	/// doubling lengths, read as a published parse reads, quietly first.
	/// </summary>
	[Theory]
	[InlineData("ClimbingLoose")]
	public void ARefusalAfterManyOperatorsCostsNoMoreThanItsSquare(string name)
	{
		var fixture = Fixture(name);
		var program = Reading.Program(fixture.Grammar, new IrLowering.Options(AsRecorded: true));
		var steps   = new List<long>();

		foreach (var count in new[] { 16, 32, 64 })
		{
			var input     = string.Concat(Enumerable.Repeat("1^", count)) + "1)";
			var evaluator = new IrEvaluator(program, new RecordingHost()) { StepBudget = 10_000_000 };

			Assert.False(evaluator.ParseQuietlyFirst(fixture.Entry, input).Outcome.Accepted);

			steps.Add(evaluator.Steps);
		}

		output.WriteLine(string.Join(" ", steps));

		Assert.True(steps[2] < 4.5 * steps[1] && steps[1] < 4.5 * steps[0], string.Join(" ", steps));
	}

	/// <summary>The items the generated parser kept of a refusal, whatever set each stood in.</summary>
	static HashSet<string> Items(string[]? first, string[][]? tied)
	{
		return [.. (first ?? []).Concat((tied ?? []).SelectMany(static one => one))];
	}
}
