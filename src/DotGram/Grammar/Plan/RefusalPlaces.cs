using System;
using System.Collections.Generic;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Plan;

/// <summary>
/// What every machine needs to word a refusal by one rule, as facts of the grammar's places: each place that can
/// record a refusal, its number in the walk of each publication, what a repetition's next turn records where the
/// repetition stops, which calls open the scope of a lexeme, and which rules can begin nothing.
/// </summary>
/// <remarks>
/// <para>
/// A place is a literal that reads something, a class, a guard, a negative look or a call: whatever a refusal can be
/// recorded at, by identity. A copy of a place made by settling, inlining, a scan or lowering to flat is the place it
/// was copied from (<see cref="RecognitionGraph.Original"/>), so that every copy records as the one place.
/// </para>
/// <para>
/// An identity (<see cref="RefusalPlace.ID"/>) is the grammar's: one generated body of a rule serves every publication
/// of its grammar, so a record holds the identity of its place and not a publication's number for it. The number is
/// the publication's (<see cref="Numbers"/>): the publication's trivia first, then the body of the published rule from
/// left to right as it is written; at a call, the body of the called rule right there, if the walk has not been in it
/// yet, before the rest of the calling body. A body is numbered once, at the first call that reaches it; a later call
/// of the same rule takes a number of its own, and the places inside keep theirs. Files do not enter the order: a rule
/// of an included grammar, of the grammar of a base class or of the standard library is numbered where the walk first
/// reaches it, wherever it is written.
/// </para>
/// <para>
/// A message lists each item once, placed by the smallest number among the places that named it and stand at the
/// refusal; items that can begin only with spacing after all others; the end of the input last.
/// </para>
/// </remarks>
sealed class RefusalPlaces
{
	public RefusalPlaces(
		IReadOnlyList<RefusalPlace> places, IReadOnlyDictionary<Node, RefusalPlace> byNode,
		IReadOnlyDictionary<Publication, IReadOnlyList<int>> numbers, IReadOnlyDictionary<Node, IReadOnlyList<RefusalPlace>> nextTurns,
		IReadOnlyDictionary<Node, LexemeScope> scopes, IReadOnlyCollection<RuleSymbol> beginNothing)
	{
		Places       = places;
		ByNode       = byNode;
		Numbers      = numbers;
		NextTurns    = nextTurns;
		Scopes       = scopes;
		BeginNothing = beginNothing;
	}

	/// <summary>
	/// Every place some publication reaches, by identity: the place with identity <c>i</c> stands at <c>i</c>, and 0 is
	/// the end of the input wanted after a published rule.
	/// </summary>

	public IReadOnlyList<RefusalPlace> Places { get; }

	/// <summary>The place of a node, by identity; a copy of a node is asked for as the node it was copied from.</summary>
	public IReadOnlyDictionary<Node, RefusalPlace> ByNode { get; }

	/// <summary>
	/// For each publication, the number of each place by its identity, in the publication's walk; -1 for a place the
	/// publication does not reach.
	/// </summary>
	public IReadOnlyDictionary<Publication, IReadOnlyList<int>> Numbers { get; }

	/// <summary>
	/// For each repetition (<see cref="Node.Repeat"/>, <see cref="Node.Counted"/>), the places an attempt of a next
	/// turn records at the place the repetition stopped: what it would have taken there. Not the body's first set: a
	/// negative look records a place and names nothing, a positive look records what it looks for, a guard is the
	/// weakest item, a lexeme is its call and not its insides, and a place of the trivia records only where the input
	/// ran out, as it does wherever the trivia reads.
	/// </summary>
	public IReadOnlyDictionary<Node, IReadOnlyList<RefusalPlace>> NextTurns { get; }

	/// <summary>
	/// For each call of a rule that reads one lexeme, whether it opens the lexeme's scope: the outermost call of a
	/// lexeme does, a call inside one does not, and a call the trivia makes is no lexeme's. A call met on paths of both
	/// kinds is <see cref="LexemeScope.Both"/>, and asks the reading at the time.
	/// </summary>
	public IReadOnlyDictionary<Node, LexemeScope> Scopes { get; }

	/// <summary>The rules no text reads as: never named, whatever they record inside.</summary>
	public IReadOnlyCollection<RuleSymbol> BeginNothing { get; }

	/// <summary>
	/// How many steps working out <see cref="BeginNothing"/> took: what a test holds to the size of the grammar, so that
	/// the work stays linear in how deeply it nests.
	/// </summary>
	public long BeginNothingSteps { get; init; }

	/// <summary>The place of a node, or null where it is none; a copy is asked for as its original.</summary>
	public RefusalPlace? Of(RecognitionGraph graph, Node node)
	{
		return ByNode.TryGetValue(graph.Original(node), out var place) ? place : null;
	}
}

/// <summary>One place that can record a refusal, as every publication of its grammar shares it.</summary>
/// <param name="ID">The identity of the place in its grammar: a constant a record holds.</param>
/// <param name="Node">
/// The node, as the rule's own body holds it; null for the end of the input wanted after a published rule, the place
/// with identity 0, which every publication numbers last.
/// </param>
/// <param name="Kind">What records there.</param>
/// <param name="Items">What the place names where it refuses, as a refusal says it; empty where it names nothing.</param>
/// <param name="Spacing">Whether what it names can begin only with a space, a tab or a line break.</param>
sealed record RefusalPlace(int ID, Node? Node, RefusalPlaceKind Kind, IReadOnlyList<string> Items, bool Spacing);

/// <summary>What records at a place.</summary>
enum RefusalPlaceKind
{
	/// <summary>A literal, refused at the character it did not find.</summary>
	Literal,

	/// <summary>A class.</summary>
	Class,

	/// <summary>A guard that said no: the weakest item.</summary>
	Guard,

	/// <summary>A negative look refused where the input was there: the place is recorded, nothing is named.</summary>
	Silent,

	/// <summary>The end of the input wanted: <c>eof</c>, <c>?!any</c>, or what follows the published rule.</summary>
	End,

	/// <summary>A call of a rule that reads one lexeme, named where it read nothing.</summary>
	Lexeme,

	/// <summary>A call of a rule with its own words (<c>on fail</c>), which are the whole answer.</summary>
	Words,

	/// <summary>Any other call: it records nothing of its own.</summary>
	Call,
}

/// <summary>Whether a call of a lexeme opens its scope.</summary>
enum LexemeScope
{
	/// <summary>Never met where a lexeme is read: the trivia's, or a rule that can begin nothing.</summary>
	None,

	/// <summary>Met with no lexeme around it: it opens the scope.</summary>
	Opens,

	/// <summary>Met inside a lexeme: part of it, no scope of its own.</summary>
	Nested,

	/// <summary>Met both ways, on different paths.</summary>
	Both,
}
