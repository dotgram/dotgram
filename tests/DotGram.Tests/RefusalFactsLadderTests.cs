using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The walks that work a grammar's refusal facts out (<see cref="Machine.RefusalPlaces"/>), held to the size of the
/// grammar on ladders of the shapes that would make them grow faster: each rung twice the one before, and each rung's
/// steps at most two and a half times the last's. Steps and not time, so that a busy machine does not fail them.
/// </summary>
public sealed class RefusalFactsLadderTests
{
	static RefusalPlaces Places(string grammar)
	{
		var graph = RefusalRecorderTests.Graph(grammar);

		return new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings()).RefusalPlaces();
	}

	/// <summary>
	/// Each rung's steps, written out, then held: twice the grammar, at most two and a half times the steps. Held as each
	/// rung is read, so that work that grows faster stops the ladder before the next rung.
	/// </summary>
	static void Climb(string ladder, IEnumerable<int> rungs, Func<int, long> steps)
	{
		var climbed = new List<(int Rung, long Steps)>();

		foreach (var rung in rungs)
		{
			climbed.Add((rung, steps(rung)));

			TestContext.Current.TestOutputHelper?.WriteLine($"{ladder}\t{rung}\t{climbed[^1].Steps}");

			if (climbed.Count > 1)
				Assert.True(
					climbed[^1].Steps * 2 <= climbed[^2].Steps * 5,
					$"{ladder}: {climbed[^1].Steps} steps at {climbed[^1].Rung}, {climbed[^2].Steps} at {climbed[^2].Rung}");
		}
	}

	static IEnumerable<int> Doubling(int from, int to)
	{
		for (var rung = from; rung <= to; rung *= 2)
			yield return rung;
	}

	/// <summary>
	/// A chain of rules, each the next and a literal, written so that the rules come before the ones they call: what
	/// begins nothing, worked out a pass over the rules at a time, would learn one rule a pass.
	/// </summary>
	[Fact]
	public void What_begins_nothing_is_worked_out_in_steps_linear_in_a_chain_written_backwards()
	{
		Climb("begin-nothing", Doubling(250, 4000), static length =>
		{
			var text = new StringBuilder();

			for (var i = 1; i < length; i++)
				text.Append($"R{i} = R{i + 1} & 'a'\n");

			text.Append($"R{length} = 'a'\nparse R1\n");

			return Places(text.ToString()).Steps.BeginNothing;
		});
	}

	/// <summary>
	/// A chain of rules that each can begin empty only because the one before can, and one sequence of every rule of the
	/// chain, written in the order of the chain: whether a rule can begin empty, worked out from the rules the way they
	/// are reached, would learn the chain a rule at a time and walk the sequence again each time, up to the rule learnt.
	/// </summary>
	[Fact]
	public void What_begins_empty_is_worked_out_in_steps_linear_in_a_sequence_of_a_chain()
	{
		Climb("begin-empty", Doubling(250, 4000), static length =>
		{
			var text = new StringBuilder("A1 = 'z'?\n");

			for (var i = 2; i <= length; i++)
				text.Append($"A{i} = A{i - 1} | \"q{i}\"\n");

			text.Append($"P0 = A{length} & 'p'\n");
			text.Append("R = ").Append(string.Join(" & ", Enumerable.Range(1, length).Select(static i => $"A{i}"))).Append(" & 'x'\n");
			text.Append("parse P0\nparse R\n");

			return Places(text.ToString()).Steps.Turns;
		});
	}

	/// <summary>
	/// An expression's chain of precedence: <paramref name="length"/> rules, each the next one and a repetition of an
	/// operator and the next, down to a choice of <paramref name="bottom"/> alternatives that each begin with a literal.
	/// </summary>
	static string Chain(int length, int bottom)
	{
		var text = new StringBuilder("trivia = [' ']*\n");

		for (var i = 1; i < length; i++)
			text.Append($"E{i} = E{i + 1} & (\"o{i}\" & E{i + 1})*\n");

		text.Append($"E{length} = ").Append(string.Join(" | ", Enumerable.Range(1, bottom).Select(static k => $"\"k{k}\" & 'x'"))).Append('\n');

		return text.ToString();
	}

	/// <summary>Repetitions that each begin with a call of the head of one chain of precedence, as a list of expressions does.</summary>
	static string Repeated(int repetitions, int length, int bottom)
	{
		return Chain(length, bottom) +
			"S = " + string.Join(" & ", Enumerable.Range(1, repetitions).Select(static r => $"(E1 & \"t{r}\")*")) + "\nparse S\n";
	}

	/// <summary>What the next turn of each repetition records, where every repetition begins with a call into one chain.</summary>
	[Fact]
	public void The_next_turns_of_repetitions_into_one_chain_are_worked_out_in_linear_steps()
	{
		Climb("turns-repetitions", Doubling(50, 800), static repetitions => Places(Repeated(repetitions, 20, 8)).Steps.Turns);
		Climb("turns-length", Doubling(5, 80), static length => Places(Repeated(100, length, 8)).Steps.Turns);
	}

	/// <summary>
	/// The places that would name what a choice begins with, where every choice's alternatives begin with a call into
	/// one chain: asked of every choice of the grammar, as the printer asks it of every merged place.
	/// </summary>
	[Fact]
	public void The_places_of_merged_sites_are_worked_out_in_linear_steps()
	{
		Climb("sets-choices", Doubling(50, 800), static choices => Merged(choices, 20));
	}

	/// <summary>
	/// The choices and the chain their alternatives begin with grown together: what each choice begins with, walked
	/// down the chain again for every choice, would grow as their product.
	/// </summary>
	[Fact]
	public void The_places_of_merged_sites_stay_linear_where_the_choices_and_their_chain_grow_together()
	{
		Climb("sets-both", Doubling(10, 160), static size => Merged(size, size));
	}

	/// <summary>
	/// The steps of asking what every choice of a grammar begins with, and of what the rules they enter begin with, where <paramref name="choices"/> choices each have
	/// two alternatives that begin with a call of the head of a chain of precedence <paramref name="length"/> rules long.
	/// </summary>
	static long Merged(int choices, int length)
	{
		var text = new StringBuilder(Chain(length, 8));

		for (var i = 1; i <= choices; i++)
			text.Append($"C{i} = E1 & \"c{i}\" | E1 & \"d{i}\" | \"e{i}\"\n");

		text.Append("S = ").Append(string.Join(" & ", Enumerable.Range(1, choices).Select(static i => $"C{i}"))).Append("\nparse S\n");

		var graph  = RefusalRecorderTests.Graph(text.ToString());
		var places = new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings()).RefusalPlaces();

		foreach (var body in graph.Bodies.Values)
			foreach (var choice in NodeWalk.Descendants(body).OfType<Node.Choice>())
				places.Begun(choice.Nodes);

		return places.Steps.Sets + places.Steps.Turns;
	}

	/// <summary>Which calls open a lexeme's scope, over many publications of one shared body.</summary>
	[Fact]
	public void The_scopes_of_many_publications_of_one_body_are_worked_out_in_linear_steps()
	{
		Climb("scopes-publications", Doubling(25, 400), static publications =>
		{
			var text = new StringBuilder(Chain(20, 8));

			for (var i = 1; i <= publications; i++)
				text.Append($"P{i} = E1 & \"p{i}\"\nparse P{i}\n");

			return Places(text.ToString()).Steps.Scopes;
		});
	}

	/// <summary>Whether a call is the seam, over many publications, every rule of which has the grammar's trivia.</summary>
	[Fact]
	public void Telling_the_seam_apart_takes_steps_linear_in_the_publications()
	{
		Climb("seam-publications", Doubling(25, 400), static publications =>
		{
			var text = new StringBuilder("trivia = [' ']*\nW = ['a'..'z']+\n");

			for (var i = 1; i <= publications; i++)
				text.Append($"P{i} = W & \"p{i}\" & W\nparse P{i}\n");

			return Places(text.ToString()).Steps.Seam;
		});
	}

	/// <summary>Whether a lexeme can begin only with spacing, over many calls of one lexeme.</summary>
	[Fact]
	public void Whether_a_lexeme_begins_with_spacing_takes_steps_linear_in_its_calls()
	{
		Climb("spacing-calls", Doubling(250, 4000), static calls =>
		{
			var text = new StringBuilder("trivia = [' ']*\nDigit = ['0'..'9']\nDigits = Digit+\nW = Digits ~ '.' ~ Digits\nS = ");

			text.Append(string.Join(" & ", Enumerable.Range(1, calls).Select(static _ => "W")));
			text.Append("\nparse S\n");

			return Places(text.ToString()).Steps.Spacing;
		});
	}

	/// <summary>
	/// The chain and the repetitions into it grown together: the shape the ladders above hold apart, where work per
	/// repetition as large as the chain would grow as their product.
	/// </summary>
	[Fact]
	public void The_next_turns_stay_linear_where_the_chain_and_its_callers_grow_together()
	{
		Climb("turns-both", Doubling(10, 160), static size => Places(Repeated(size, size, 8)).Steps.Turns);
		Climb("scopes-both", Doubling(10, 160), static size =>
		{
			var text = new StringBuilder(Chain(size, 8));

			for (var i = 1; i <= size; i++)
				text.Append($"P{i} = E1 & \"p{i}\"\nparse P{i}\n");

			return Places(text.ToString()).Steps.Scopes;
		});
	}
}
