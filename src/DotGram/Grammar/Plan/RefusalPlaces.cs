using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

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
/// <para>
/// The facts are the graph's: worked out once for a compiled graph and shared by every machine of its file, since what
/// a place names does not depend on which of them asks (<see cref="CheckedAcrossMachines"/>). Every walk that works them
/// out is linear in the grammar, and reads the compile's token as the walks beside it do.
/// </para>
/// </remarks>
sealed class RefusalPlaces
{
	public RefusalPlaces(
		IReadOnlyList<RefusalPlace> places, IReadOnlyDictionary<Node, RefusalPlace> byNode,
		Func<IReadOnlyDictionary<Publication, IReadOnlyList<int>>> numbers, IReadOnlyDictionary<Node, IReadOnlyList<RefusalPlace>> nextTurns,
		IReadOnlyDictionary<Node, LexemeScope> scopes, IReadOnlyCollection<RuleSymbol> beginNothing,
		Func<IReadOnlyList<Node>, IReadOnlyList<RefusalPlace>> begun,
		Func<IReadOnlyList<Node>, Func<Node, bool>, string, IReadOnlyList<RefusalPlace>> stopped, RefusalPlace nameless,
		IReadOnlyDictionary<RuleSymbol, RefusalPlace> tops, Func<RefusalWalks> walks)
	{
		Places       = places;
		Nameless     = nameless;
		Tops         = tops;
		ByNode       = byNode;
		_numbers     = new Lazy<IReadOnlyDictionary<Publication, IReadOnlyList<int>>>(numbers);
		NextTurns    = nextTurns;
		Scopes       = scopes;
		BeginNothing = beginNothing;
		_begun       = begun;
		_stopped     = stopped;
		_walks       = new Lazy<RefusalWalks>(walks);
	}

	readonly Lazy<IReadOnlyDictionary<Publication, IReadOnlyList<int>>> _numbers;

	readonly Lazy<RefusalWalks> _walks;

	readonly Func<IReadOnlyList<Node>, IReadOnlyList<RefusalPlace>> _begun;

	readonly Func<IReadOnlyList<Node>, Func<Node, bool>, string, IReadOnlyList<RefusalPlace>> _stopped;

	/// <summary>
	/// For a test: whether a place asked for where the walk of the publications did not reach it throws, rather than
	/// being none. Such a place would take its identity from the order it was asked in. Not a setting; nothing a parser
	/// says depends on it.
	/// </summary>
	internal static bool CheckedMinting
	{
		get { return _checkedMinting.Value; }
		set { _checkedMinting.Value = value; }
	}

	static readonly AsyncLocal<bool> _checkedMinting = new();

	/// <summary>
	/// For a test: whether every machine works the facts out again through its own settings and holds them to the ones
	/// its graph shares, throwing where they differ. Not a setting; nothing a parser says depends on it.
	/// </summary>
	internal static bool CheckedAcrossMachines
	{
		get { return _checkedAcrossMachines.Value; }
		set { _checkedAcrossMachines.Value = value; }
	}

	static readonly AsyncLocal<bool> _checkedAcrossMachines = new();

	/// <summary>
	/// The places, by identity: the place with identity <c>i</c> stands at <c>i</c>, and 0 is the end of the input
	/// wanted after a published rule. Publications' walks reach them, except <see cref="Nameless"/> and those of
	/// <see cref="Tops"/>, which no walk reaches and no publication numbers.
	/// </summary>

	public IReadOnlyList<RefusalPlace> Places { get; }

	/// <summary>
	/// The one place that names nothing and stands for no node: what a look at the character behind records, and over
	/// kinds two tokens that do not meet. Every such site of the grammar records at it alike, as they name nothing and no
	/// rule tells them apart. Its identity follows every place a publication reaches, so that it moves none of theirs;
	/// no publication numbers it.
	/// </summary>
	public RefusalPlace Nameless { get; }

	/// <summary>
	/// For each published rule with words of its own (<c>on fail</c>, or what a forwarder that vanished into it said), the
	/// place of the call of it a publication's entry makes, which no rule's body holds: it says the words, as a call of the
	/// rule anywhere does. Identities after every place a publication reaches; no publication numbers them.
	/// </summary>
	public IReadOnlyDictionary<RuleSymbol, RefusalPlace> Tops { get; }

	/// <summary>The place of a node, by identity; a copy of a node is asked for as the node it was copied from.</summary>
	public IReadOnlyDictionary<Node, RefusalPlace> ByNode { get; }

	/// <summary>
	/// For each publication, the number of each place by its identity, in the publication's walk; -1 for a place the
	/// publication does not reach.
	/// </summary>
	/// <remarks>What a test asks; worked out the first time it is asked.</remarks>
	public IReadOnlyDictionary<Publication, IReadOnlyList<int>> Numbers => _numbers.Value;

	/// <summary>
	/// The walk <see cref="Numbers"/> is worked out of, as a parser keeps it to number a publication's places where one
	/// of its refusals is first said: each body's places in the order the walk meets them, and what each publication
	/// begins its walk with. Worked out the first time it is asked.
	/// </summary>
	public RefusalWalks Walks => _walks.Value;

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

	/// <summary>How many steps each walk that works the facts out took: what the tests hold to the size of the grammar.</summary>
	public RefusalSteps Steps { get; init; } = new();

	/// <summary>The place of a node, or null where it is none; a copy is asked for as its original.</summary>
	public RefusalPlace? Of(RecognitionGraph graph, Node node)
	{
		return ByNode.TryGetValue(graph.Original(node), out var place) ? place : null;
	}

	/// <summary>
	/// The places an attempt of the nodes records where it begins, each once: what would name the items of a place that
	/// merges what several alternatives begin with. Worked out as <see cref="NextTurns"/> is, every rule's part once.
	/// </summary>
	/// <remarks>A node the walk of the publications did not reach records nothing here.</remarks>
	public IReadOnlyList<RefusalPlace> Begun(IReadOnlyList<Node> nodes)
	{
		return _begun(nodes);
	}

	/// <summary>
	/// <see cref="Begun"/> where some negative looks refuse: the walk goes no further than one of them, so that nothing
	/// behind it is recorded where the walk began.
	/// </summary>
	/// <param name="refuses">Whether a negative look refuses, by its node.</param>
	/// <param name="key">What tells one such question from another: the same key asks the same looks.</param>
	public IReadOnlyList<RefusalPlace> Begun(IReadOnlyList<Node> nodes, Func<Node, bool> refuses, string key)
	{
		return _stopped(nodes, refuses, key);
	}

	/// <summary>Where two workings-out of one graph's facts differ, said for a message; null where they agree.</summary>
	/// <remarks>
	/// Places by identity, their kinds, what they name and their nodes; the identity of the place that names nothing; each
	/// published rule's place for the entry's call of it, by rule; the next turns; the scopes; what begins nothing.
	/// </remarks>
	public string? Differs(RefusalPlaces other)
	{
		if (other.Places.Count != Places.Count)
			return $"{Places.Count} places against {other.Places.Count}";

		for (var i = 0; i < Places.Count; i++)
		{
			var one = Places[i];
			var two = other.Places[i];

			if (one.Kind != two.Kind || one.Spacing != two.Spacing || one.Trivia != two.Trivia || !ReferenceEquals(one.Node, two.Node) ||
				!one.Items.SequenceEqual(two.Items, StringComparer.Ordinal))
				return $"place {i}: {one} against {two}";
		}

		if (Nameless.ID != other.Nameless.ID)
			return $"the place that names nothing: {Nameless.ID} against {other.Nameless.ID}";

		if (Tops.Count != other.Tops.Count || Tops.Any(one => !other.Tops.TryGetValue(one.Key, out var top) || top.ID != one.Value.ID))
			return "the places of the entries' calls of the published rules";

		if (NextTurns.Count != other.NextTurns.Count)
			return $"{NextTurns.Count} repetitions against {other.NextTurns.Count}";

		foreach (var pair in NextTurns)
			if (!other.NextTurns.TryGetValue(pair.Key, out var others) || !pair.Value.Select(static one => one.ID).SequenceEqual(others.Select(static one => one.ID)))
				return $"the next turn of {pair.Key}";

		if (Scopes.Count != other.Scopes.Count || Scopes.Any(one => !other.Scopes.TryGetValue(one.Key, out var told) || told != one.Value))
			return "the scopes of the lexemes' calls";

		if (BeginNothing.Count != other.BeginNothing.Count || !BeginNothing.All(other.BeginNothing.Contains))
			return "the rules that begin nothing";

		return null;
	}
}

/// <summary>
/// The walk that numbers each publication's places (<see cref="RefusalPlaces.Numbers"/>), cut into what a parser can
/// keep: each walked body once, as the places it meets in order, a call with the body it goes into first; and for each
/// publication, the body of its trivia, of its rule and the place of the entry's call of the rule.
/// </summary>
/// <param name="Bodies">
/// Each body the walks go through, by index: the bodies of the rules the publications reach, then the trivia of each.
/// A step is a place and, for a call of a rule with a body, the index of that body; -1 for any other step.
/// </param>
/// <param name="Publications">
/// Each publication, in the order of their names (the order the identities follow): its trivia's body or -1, its rule's
/// body, and the place of the entry's call of its rule or -1.
/// </param>
/// <param name="Order">The publications in that order, for an entry to find its own index by.</param>
sealed record RefusalWalks(
	IReadOnlyList<IReadOnlyList<(int Place, int Called)>> Bodies,
	IReadOnlyList<(int Trivia, int Rule, int Top)> Publications,
	IReadOnlyList<Publication> Order);

/// <summary>How many steps each walk that works <see cref="RefusalPlaces"/> out took, by walk.</summary>
sealed class RefusalSteps
{
	/// <summary>Working out the rules that begin nothing.</summary>
	public long BeginNothing { get; set; }

	/// <summary>The walk of the publications that gives every place its identity.</summary>
	public long Identities { get; set; }

	/// <summary>What each repetition's next turn records, and what each rule records where it begins.</summary>
	public long Turns { get; set; }

	/// <summary>What the places that merge several alternatives would name (<see cref="RefusalPlaces.Begun"/>).</summary>
	public long Sets { get; set; }

	/// <summary>Which calls open a lexeme's scope.</summary>
	public long Scopes { get; set; }

	/// <summary>Whether lexemes begin only with spacing.</summary>
	public long Spacing { get; set; }

	/// <summary>Telling the seam apart from other calls.</summary>
	public long Seam { get; set; }
}

/// <summary>One place that can record a refusal, as every publication of its grammar shares it.</summary>
/// <param name="ID">The identity of the place in its grammar: a constant a record holds.</param>
/// <param name="Node">
/// The node, as the rule's own body holds it; null for the end of the input wanted after a published rule, the place
/// with identity 0, which every publication numbers last, for the place that names nothing
/// (<see cref="RefusalPlaces.Nameless"/>) and for the call of a published rule an entry makes (<see cref="RefusalPlaces.Tops"/>).
/// </param>
/// <param name="Kind">What records there.</param>
/// <param name="Items">What the place names where it refuses, as a refusal says it; empty where it names nothing.</param>
/// <param name="Spacing">Whether what it names can begin only with a space, a tab or a line break.</param>
/// <param name="Trivia">
/// Whether it stands in a rule only the trivia reads: what it refuses is said only where the input ran out, as a refusal
/// inside the trivia is recorded, however the reading came to name it.
/// </param>
sealed record RefusalPlace(int ID, Node? Node, RefusalPlaceKind Kind, IReadOnlyList<string> Items, bool Spacing, bool Trivia = false);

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

	/// <summary>A text read again (<c>$q</c>), named by its binding as it is written.</summary>
	Same,

	/// <summary>The one place that names nothing and stands for no node (<see cref="RefusalPlaces.Nameless"/>).</summary>
	Nameless,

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
