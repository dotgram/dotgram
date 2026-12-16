using System;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>An inclusive range of input items.</summary>
/// <remarks>
/// An item is a text unit of the language the parser is generated in (<see cref="ITargetLanguage.TextUnit"/>):
/// a UTF-16 code unit, the only one there is, which is why it is a <see cref="char"/>. Where a stage
/// needs the whole alphabet or its last unit, it asks <see cref="All"/> and <see cref="Last"/> rather than
/// writing the bounds of a <see cref="char"/> out again.
/// </remarks>
readonly record struct CharRange(char From, char To)
{
	/// <summary>The first text unit there is.</summary>
	public const char First = char.MinValue;

	/// <summary>The last text unit there is.</summary>
	public const char Last = char.MaxValue;

	/// <summary>Every text unit there is.</summary>
	public static CharRange All => new(First, Last);

	public bool IsSingle => From == To;

	public override string ToString()
	{
		return IsSingle ? Quote(From) : $"{Quote(From)}..{Quote(To)}";
	}

	internal static string Quote(char value)
	{
		// Unlike a message about the input, a set keeps every other character as the grammar wrote it.
		return $"'{CharacterText.Escape(value) ?? value.ToString()}'";
	}
}

/// <summary>
/// What a grammar means, stripped of how it was written.
/// </summary>
/// <remarks>
/// <para>
/// Flat, like the shapes it comes from, and with almost no locations: a graph node is
/// not a place in a file, and diagnostics raised here point at the rule being normalized,
/// whose declaration knows where it is. The exception is the C# a grammar hands over
/// verbatim — a <c>when</c> or a <c>=&gt;</c> — which keeps where it was written, because
/// the C# compiler will have things of its own to say about it and has to say them on the
/// grammar's line (§7.6).
/// </para>
/// <para>
/// Deliberately smaller than the syntax tree: groups are flattened, literals merged,
/// character alternatives folded into sets. What it keeps is rule boundaries — those
/// are what diagnostics are phrased in terms of, so inlining rules the way Roc's macro
/// did would buy speed at the cost of every message.
/// </para>
/// </remarks>
abstract record Node
{
	/// <summary>
	/// The operands this node is written over, in the order the notation writes them.
	/// </summary>
	/// <remarks>
	/// A record's members are its structure, so this is not an index kept beside the tree
	/// that can drift out of step with it — a node that gains an operand gains it here.
	/// Computed, so it stays out of equality.
	/// </remarks>
	public virtual IEnumerable<Node> Children => [];

	/// <summary>Matches nothing at all, and succeeds. What `none` lowers to.</summary>
	public sealed record Empty : Node
	{
		public static readonly Empty Instance = new();

		public override string ToString()
		{
			return "none";
		}
	}

	/// <summary>One input item drawn from a set.</summary>
	public sealed record Element(
		bool                     IsNegated,
		IReadOnlyList<CharRange> Ranges,
		IReadOnlyList<string>    Categories,
		IReadOnlyList<Symbol>    References) : Node
	{
		/// <summary>
		/// The set as a refusal and a diagnostic say it: its ranges, then its categories by name,
		/// then its references.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A category is said by its name and never by the characters it holds, and what it holds
		/// already is not said beside it: a range all of whose characters are of the set's
		/// categories, and a category inside another of them. <c>[\p{L} | 'a'..'z' | '_']</c> and
		/// <c>'a' | [\p{L} | '_']</c>, which merge into one set, are <c>['_' | \p{L}]</c>;
		/// <c>[\p{L} | \p{Lu}]</c> is <c>[\p{L}]</c>. The set is the same either way, negated or
		/// not, so what is left out says nothing it did not.
		/// </para>
		/// <para>
		/// Only what a category is known to hold is left out: a reference is a rule or a predicate
		/// of the host, and neither absorbs nor is absorbed. What a category holds is the
		/// generator's own table (<see cref="UnicodeCategories"/>), so the text is the same on
		/// every runtime.
		/// </para>
		/// </remarks>
		public override string ToString()
		{
			var parts      = new List<string>();
			var categories = SaidCategories();
			var mask       = 0;

			foreach (var category in categories)
				mask |= UnicodeCategories.Mask(category);

			foreach (var range in Ranges)
				if (mask == 0 || !UnicodeCategories.Holds(mask, range.From, range.To))
					parts.Add(range.ToString());

			foreach (var category in categories)  parts.Add($@"\p{{{category}}}");
			foreach (var reference in References) parts.Add(reference.Name);

			return $"[{(IsNegated ? "^ " : "")}{string.Join(" | ", parts)}]";
		}

		/// <summary>
		/// The categories a set is said with, in the order written: each but those that another of
		/// them holds whole, and of two that hold the same, the first.
		/// </summary>
		IReadOnlyList<string> SaidCategories()
		{
			if (Categories.Count < 2)
				return Categories;

			var said = new List<string>(Categories.Count);

			for (var i = 0; i < Categories.Count; i++)
			{
				var mine = UnicodeCategories.Mask(Categories[i]);
				var held = false;

				for (var j = 0; j < Categories.Count && !held; j++)
				{
					if (j == i)
						continue;

					var theirs = UnicodeCategories.Mask(Categories[j]);

					held = mine != 0 && (mine & ~theirs) == 0 && (mine != theirs || j < i);
				}

				if (!held)
					said.Add(Categories[i]);
			}

			return said;
		}
	}

	/// <summary>A fixed run of input items.</summary>
	public sealed record Literal(string Text) : Node
	{
		/// <summary>Whether this matches without regard to case (`"text"i`, `'x'i`).</summary>
		public bool IgnoreCase { get; init; }

		public override string ToString()
		{
			return (Text.Length == 1 ? CharRange.Quote(Text[0]) : $"\"{Text}\"") + (IgnoreCase ? "i" : "");
		}
	}

	public sealed record Sequence(IReadOnlyList<Node> Nodes) : Node
	{
		public override IEnumerable<Node> Children => Nodes;

		public override string ToString()
		{
			return string.Join(" & ", Nodes);
		}
	}

	public sealed record SwitchSelection(Guard Selector, IReadOnlyList<string?> Labels);

	public sealed record Choice(IReadOnlyList<Node> Nodes) : Node
	{
		/// <summary>A computed dispatch, rather than an ordered backtracking choice.</summary>
		public SwitchSelection? Selection { get; init; }
		public Choice Rebuild(IReadOnlyList<Node> nodes)
		{
			return this with { Nodes = nodes };
		}

		public override IEnumerable<Node> Children => Selection is { } selection
			? new Node[] { selection.Selector }.Concat(Nodes) : Nodes;

		public override string ToString()
		{
			return Selection is { } selection
			? $"switch {selection.Selector.Text} {{ " + string.Join(" ", Nodes.Select((node, index) =>
				(selection.Labels[index] is { } label ? $"case {label}" : "default") + $": {node}")) + " }"
			: $"({string.Join(" | ", Nodes)})";
		}
	}

	/// <summary>An explicit commit-on-success backtracking boundary.</summary>
	public sealed record Atomic(Node Body) : Node
	{
		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			return $"{{ {Body} }}";
		}
	}

	/// <summary>
	/// A mark standing over one operand's extent, read by the hooks inside it (§7.8).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Transparent to recognition, and every analysis here treats it so: the text this
	/// matches, where it may fail, what doors it leaves and what it retains are its body's,
	/// unchanged. What it adds happens after the parse is accepted — the walk that runs the
	/// <c>=&gt;</c> factories sees the mark opened and closed around them, and a factory
	/// that names <c>parserState</c> is handed the marks in force where it stands.
	/// </para>
	/// <para>
	/// A node rather than a fact keyed by which node: passes here rebuild the tree freely,
	/// and a fact carried by identity is a fact a rebuild can drop — which is a defect this
	/// implementation has already had once, in a pass that inlined transparent nodes. What
	/// is structure cannot be dropped without the compiler saying so.
	/// </para>
	/// </remarks>
	public sealed record Marked(Node Body, string Text) : Node
	{
		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			return $"{Body} with state {Text}";
		}
	}

	public sealed record Repeat(Node Body, int Min, int? Max) : Node
	{
		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			return (Min, Max) switch
			{
				(0, 1) => $"{Repeated}?",
				(0, null) => $"{Repeated}*",
				(1, null) => $"{Repeated}+",
				var (min, max) when min == max => $"{Repeated}{{{min}}}",
				(var min, null) => $"{Repeated}{{{min},}}",
				var (min, max) => $"{Repeated}{{{min},{max}}}",
			};
		}

		/// <summary>
		/// The body, bracketed where the quantifier would otherwise read as applying to the
		/// last operand alone. A choice brackets itself; a capture binds tighter than a
		/// quantifier anyway (§10), so only a sequence needs it — and a block, whose body would
		/// otherwise seem to take the quantifier.
		/// </summary>
		string Repeated => Body is Sequence or Block ? $"({Body})" : Body.ToString();
	}

	public sealed record Lookahead(bool IsPositive, Node Body) : Node
	{
		/// <summary>
		/// Whether this is the look a grammar that names <c>eos</c> puts before a class that calls a
		/// predicate, so that the class is not read at the end of a segment: the generator's, never
		/// an author's, whatever it refuses.
		/// </summary>
		public bool BeforeSegmentEnd { get; init; }

		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			return $"{(IsPositive ? "?=" : "?!")}{Body}";
		}
	}

	/// <summary>
	/// Matches nothing, and only where the preceding input item, if any, is outside
	/// <paramref name="Test"/>.
	/// </summary>
	/// <remarks>
	/// §4.6's other half. The boundary lookahead keeps a word literal from being the
	/// start of a longer word; this keeps it from being the <em>end</em> of one — the
	/// reading backtracking otherwise finds, where an identifier hands characters back
	/// and a keyword matches mid-word. Woven by the normalizer beside the lookahead and
	/// never written by an author, which is why it needs no surface syntax. The test is
	/// an element rather than a rule: one character of lookbehind is all §4.6 asks, and
	/// all the engine emits — a single comparison against <c>text[p - 1]</c>.
	/// </remarks>
	public sealed record Behind(Element Test) : Node
	{
		public override string ToString()
		{
			return $"?<!{Test}";
		}
	}

	/// <summary>
	/// Matches nothing, and only in the parsers whose number is in <paramref name="Readings"/>.
	/// </summary>
	/// <remarks>
	/// What `when … is …` leaves where one grammar is published in several readings and the
	/// answer differs between them. Which readings keep the alternative is settled while the
	/// parsers are generated; the parsers of one rule share one machine and are handed their
	/// own number, and this is the one question left to ask — a shift and a mask. Never
	/// written by an author, so it has no surface syntax.
	/// </remarks>
	public sealed record Reading(ulong Readings) : Node
	{
		public override string ToString()
		{
			return $"?reading(0x{Readings:X})";
		}
	}

	/// <summary>
	/// Nothing may have been skipped here: what stands at this position began exactly
	/// where what stands before it ended (§4.5's <c>~</c>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Reading nothing and consuming nothing, like a look. What it asserts is about the
	/// gap rather than the input: the normalizer weaves no trivia across a <c>~</c>, and
	/// over characters that is the whole of it — two operands with no seam between them
	/// are adjacent because there is nowhere for anything to go. Over kinds a token
	/// boundary is invisible, the scanner having skipped the trivia before the token was
	/// made, so the gap has to be asked about: a token records where it began and how
	/// long it is, and adjacency is one comparison over the two.
	/// </para>
	/// <para>
	/// Which is why this is one node and not two spellings. <c>'&gt;' ~ '&gt;'</c> means
	/// the same thing in both halves of a split grammar — the shift operator and not two
	/// closing angle brackets — and the emitter renders it as nothing where the positions
	/// are already characters.
	/// </para>
	/// </remarks>
	public sealed record Glue : Node
	{
		public static readonly Glue Instance = new();

		public override string ToString()
		{
			return "~";
		}
	}

	public sealed record Capture(string Name, Node Body) : Node
	{
		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			return $"{Name}: {Body}";
		}
	}

	/// <summary>
	/// <c>$q: X</c> — what <paramref name="Body"/> matched, recorded under <paramref name="Binding"/>
	/// for a <see cref="Same"/> or a <see cref="Counted"/> later in the rule to read.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Not a capture: no member is made of it and nothing in C# sees it, so what the rule
	/// builds is what it would build without the binding. It reads what its body reads and
	/// nothing more — the record of where the body began and ended is all it adds.
	/// </para>
	/// <para>
	/// A binding under a repetition other than a plain option has already been lifted out of
	/// it by lowering: <c>($q: X)*</c> is <c>$q: (X*)</c>, the whole run, and reads "" after
	/// no turns. So a <see cref="Repeat"/> whose body holds a binding is either an option —
	/// which may leave it unbound — or one whose turns hold more than the binding, which
	/// rebinds it every turn.
	/// </para>
	/// </remarks>
	/// <param name="At">Where <c>$q:</c> was written, for a diagnostic; -1 for one the compiler made.</param>
	public sealed record Bind(TextBinding Binding, Node Body, int At = -1) : Node
	{
		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			return $"${Binding.Name}: {Body}";
		}
	}

	/// <summary>
	/// <c>$q</c> — exactly the items <paramref name="Binding"/> recorded, matched again here.
	/// </summary>
	/// <remarks>
	/// Compared item by item, ordinally, and consumed. A leaf: what it matches is decided
	/// while the parser runs, so every analysis that has to know it ahead of time answers
	/// for any text the binding's body could have matched.
	/// </remarks>
	/// <param name="At">Where <c>$q</c> was written, for a diagnostic; -1 for one the compiler made.</param>
	public sealed record Same(TextBinding Binding, int At = -1) : Node
	{
		public override string ToString()
		{
			return "$" + Binding.Name;
		}
	}

	/// <summary>
	/// <c>X{#q}</c>, <c>X{#q,}</c>, <c>X{n,#q}</c> — a repetition at least one of whose bounds is
	/// the length of a bound text, read when the repetition is reached.
	/// </summary>
	/// <remarks>
	/// A node of its own and not a <see cref="Repeat"/>, whose bounds are numbers every pass
	/// may read as numbers: a pass that took a length for one would be wrong without saying
	/// so. Where both bounds are numbers the repetition is a <see cref="Repeat"/>, always.
	/// </remarks>
	/// <param name="Max">Null where there is no upper bound.</param>
	public sealed record Counted(Node Body, CountBound Min, CountBound? Max) : Node
	{
		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			var bounds = Max is null ? $"{Min}," : Min == Max ? Min.ToString() : $"{Min},{Max}";

			return $"{(Body is Sequence or Block ? $"({Body})" : Body.ToString())}{{{bounds}}}";
		}
	}

	/// <summary>A `when` guard. Consumes nothing.</summary>
	/// <param name="At">
	/// Where the C# starts in the grammar, so that a C# error in it can be reported there
	/// (§7.6). -1 for text this compiler wrote rather than read.
	/// </param>
	/// <summary>
	/// <c>when A is B</c>: whether two recognizers have a string in common.
	/// </summary>
	/// <remarks>
	/// Answered while the parser is generated and never emitted — <see
	/// cref="GrammarNormalizer.DecideIntersections"/> replaces it with nothing where it
	/// holds and deletes the alternative around it where it does not. A node rather than
	/// something the binder folds away, because the answer depends on what `with`
	/// substituted, and that has not happened yet when the binder runs.
	/// </remarks>
	public sealed record Condition(Test Test, int At = -1) : Node
	{
		public override IEnumerable<Node> Children => Model.Test.Operands(Test);

		public override string ToString()
		{
			return $"when {Test}";
		}
	}

	public sealed record Guard(string Text, int At = -1) : Node
	{
		/// <summary>What a refusal says where this guard said no and nothing else is named (§7.5), or null.</summary>
		public string? OnFail { get; init; }

		/// <summary>The C# as the author wrote it, where the compiler reads it through names of its own; null where it is the same.</summary>
		public string? Written { get; init; }

		/// <summary>Without the position, for the passes that only read the C#.</summary>
		public void Deconstruct(out string text)
		{
			text = Text;
		}

		public override string ToString()
		{
			return $"when {Written ?? Text}";
		}
	}

	/// <summary>
	/// A `=>` construction, or one of the four the language supplies in its place.
	/// Consumes nothing, runs after the alternative matched.
	/// </summary>
	public sealed record Construct(Node Body, Construction How) : Node
	{
		public override IEnumerable<Node> Children => [Body];

		public override string ToString()
		{
			return $"{Body} => {How}";
		}
	}

	/// <summary>
	/// A C# method that reads the input itself (docs/syntax.md §7.1).
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>bool M(ReadOnlySpan&lt;char&gt; input, ref int pos)</c>. The <c>ref</c> is the
	/// method saying it moves the position, and that is taken at its word: it is handed
	/// the parser's own position and nothing checks what it did with it. A grammar that
	/// reaches into the parse takes the parse's invariants on, which §7.1 says in words.
	/// </para>
	/// <para>
	/// Consumes whatever it says it consumed, and its value is the text it covered — the
	/// same as any rule that captures nothing. §7.1's third row is the same call with an
	/// extra <c>out T value</c> parameter, handing back a value of its own instead —
	/// <see cref="HasValue"/> says which; recognition either way is identical, so the node
	/// stays a name-only leaf and never carries <c>T</c> itself (that lives on the
	/// synthesized <see cref="RuleSymbol"/> a value-returning reference is wrapped in
	/// during lowering, in <see cref="RecognitionGraph.Externals"/>).
	/// </para>
	/// </remarks>
	public sealed record External(string Name) : Node
	{
		/// <summary>Whether this is §7.1's third row rather than its second.</summary>
		public bool HasValue { get; init; }

		public bool UsesInputView { get; init; }

		public bool UsesContext { get; init; }

		/// <summary>
		/// Null for a recognizer read as it is written. True: succeeds only where the recognizer succeeds without
		/// moving; false: only where it does not (it fails or moves). Either way it consumes nothing and records
		/// nothing: the test a rule split by the guarded left-recursion rewrite asks at its entry.
		/// </summary>
		public bool? Stands { get; init; }

		/// <summary>
		/// Taken only where it moves: read as it is, and refused where it succeeds without moving, so the analyses take
		/// it at its word that it consumes. A reading of a prefix the guarded left-recursion rewrite keeps apart from
		/// the readings that stand.
		/// </summary>
		public bool Moves { get; init; }

		/// <summary>
		/// The fewest items the recognizer reads on every success, as the site's mark says (<c>@Op:+</c>): 0 where the
		/// site is not marked, which lets it stand still.
		/// </summary>
		/// <remarks>
		/// Read only by the analyses that let a recognizer stand (<see cref="FirstSets.MayStandStill"/>, the guarded
		/// rewrite's prefixes): the others take every recognizer to consume already. Checked after each success where
		/// it is called, which throws where the recognizer read less.
		/// </remarks>
		public int Least { get; init; }

		/// <summary>
		/// Whether the recognizer may succeed here without moving, where every recognizer of the host may: neither
		/// taken only where it moves (<see cref="Moves"/>) nor marked at its site to read something (<see cref="Least"/>).
		/// The one answer every analysis that lets a recognizer stand asks, so that they cannot drift apart.
		/// </summary>
		public bool MayStand => !Moves && Least == 0;

		public override string ToString()
		{
			return Least > 0 ? $"@{Name}:+" : "@" + Name;
		}
	}

	/// <summary>A call to another rule; rule boundaries survive normalization.</summary>
	public sealed record Call(RuleSymbol Rule, IReadOnlyList<Node> Arguments) : Node
	{
		/// <remarks>
		/// The arguments, not the called rule's body: a call is a boundary, and what is on
		/// the other side of it belongs to that rule (§4).
		/// </remarks>
		public override IEnumerable<Node> Children => Arguments;

		public override string ToString()
		{
			return Arguments.Count == 0 ? Rule.Name : $"{Rule.Name}({string.Join(", ", Arguments)})";
		}
	}

	/// <summary>
	/// <c>use X as …</c>: a block binding. <paramref name="Opener"/> is read where the binding stands and opens a
	/// block frame; <paramref name="Body"/> is read under it (docs/internal/design/line-blocks.md §4).
	/// </summary>
	/// <remarks>
	/// <para>
	/// The short form is lowered into this one: the elements that followed the binding in its sequence are the
	/// body, so where a frame is in force is the structure of the tree and needs no other record.
	/// </para>
	/// <para>
	/// To every pass that does not keep track of frames this reads as <c>{ Opener }</c> followed by
	/// <paramref name="Body"/>, with one difference: nothing may be moved, merged, folded, hoisted or re-associated
	/// across its boundary, and two of them are never the same shape — the body is read under the frame its own
	/// opener made. <paramref name="Site"/> keeps two bindings apart even where they are written alike.
	/// </para>
	/// <para>
	/// <paramref name="RolePattern"/> is not read where the binding stands: it is read at each later line step. So
	/// it is among the <see cref="Children"/> — a pass that asks what a rule can reach finds it — but it is not in
	/// the order of reading, and a pass that follows that order skips it.
	/// </para>
	/// </remarks>
	/// <param name="Opener">X, read whole, as <c>{ X }</c> reads it.</param>
	/// <param name="Role">What every later line of the block begins with.</param>
	/// <param name="RolePattern">P, for <see cref="BlockRole.General"/>; null for the other two roles.</param>
	/// <param name="Body">What is read under the frame: the long form's <c>in</c> operand, or the rest of the short form's sequence.</param>
	/// <param name="Site">The binding's number in the grammar; two specializations of one rule are two sites.</param>
	public sealed record Block(Node Opener, BlockRole Role, Node? RolePattern, Node Body, int Site) : Node
	{
		public override IEnumerable<Node> Children => RolePattern is null ? [Opener, Body] : [Opener, RolePattern, Body];

		public override string ToString()
		{
			var role = Role switch
			{
				BlockRole.Prefix => "prefix",
				BlockRole.Indent => "indent",
				_                => $"({RolePattern})",
			};

			// Without the site: this is the text a message quotes, and the site is the compiler's number, not
			// something the author wrote. A graph dump prints it beside the node (RecognitionGraph.Dump).
			return $"use {Opener} as {role} in ({Body})";
		}
	}

	/// <summary>
	/// A line step: <c>blockline</c>, a line break and then the prefix of every block frame in force.
	/// </summary>
	/// <remarks>
	/// Never matches nothing: it begins with a line break, which it reads as <c>eol</c> does. What it reads after
	/// the break depends on the frames in force where it is reached, not on the position alone, and it may fail
	/// after the break was read. A leaf, and not lowered into a choice of literals as <c>eol</c> is.
	/// </remarks>
	public sealed record LineStep(LineStepKind Kind) : Node
	{
		public override string ToString()
		{
			return Kind switch
			{
				LineStepKind.Block => "blockline",
				_                  => throw new InvalidOperationException($"No line step of kind {Kind}."),
			};
		}
	}

	/// <summary>
	/// The word <c>indent</c> inside <c>as (P)</c>: white space as wide as the block's width, of a length known only
	/// while the parser runs, possibly none.
	/// </summary>
	public sealed record BlockWidth : Node
	{
		public static readonly BlockWidth Instance = new();

		public override string ToString()
		{
			return "indent";
		}
	}
}

/// <summary>What every later line of a block begins with (<see cref="Node.Block"/>).</summary>
enum BlockRole
{
	/// <summary><c>as prefix</c>: the opener again.</summary>
	Prefix,

	/// <summary><c>as indent</c>: as many columns of white space as the block's width.</summary>
	Indent,

	/// <summary><c>as (P)</c>: the pattern P, where <c>indent</c> inside it is the width.</summary>
	General,
}

/// <summary>Which line step a <see cref="Node.LineStep"/> is.</summary>
enum LineStepKind
{
	/// <summary><c>blockline</c>: a line break, then the prefix of every frame in force.</summary>
	Block,
}

/// <summary>
/// What <c>$q: X</c> binds, as one thing every <c>$q</c> and <c>#q</c> that reads it points at.
/// </summary>
/// <remarks>
/// <para>
/// A symbol and not a name, compared by reference: a name is only unique within the
/// alternative that wrote it, and the passes after lowering copy bodies into other rules,
/// specialize them and inline them. Two bindings that share a spelling are two symbols
/// wherever they came from, so none of that can make one read the other's text.
/// </para>
/// <para>
/// One per name in each top-level alternative of a rule: bindings of one name on routes
/// that exclude each other — <c>('\'' &amp; $t: W &amp; '\'' | $t: W) &amp; $t</c> — are one
/// symbol, which the reference after them reads whichever route bound it. A copy of a body
/// made for another rule or another specialization gets symbols of its own.
/// </para>
/// </remarks>
sealed class TextBinding(RuleSymbol rule, int index, string name, int at)
{
	/// <summary>The rule whose text declared it — for a copy, the rule it was copied from.</summary>
	public RuleSymbol Rule { get; } = rule;

	/// <summary>Its number among the bindings lowering made for <see cref="Rule"/>, in the order written.</summary>
	public int Index { get; } = index;

	/// <summary>The name written after <c>$</c>.</summary>
	public string Name { get; } = name;

	/// <summary>Where the first <c>$q</c> naming it was written; -1 where the compiler made it.</summary>
	public int At { get; } = at;

	/// <summary>Another symbol saying the same, for a copy of the body that holds this one.</summary>
	public TextBinding Copy()
	{
		return new TextBinding(Rule, Index, Name, At);
	}

	public override string ToString()
	{
		return "$" + Name;
	}
}

/// <summary>One bound of a <see cref="Node.Counted"/>: a number, or the length of a bound text.</summary>
abstract record CountBound
{
	/// <summary>A number known when the parser is generated.</summary>
	public sealed record Items(int Count) : CountBound
	{
		public override string ToString()
		{
			return Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}
	}

	/// <summary>
	/// <c>#q</c>: how many input items <paramref name="Binding"/> recorded, read when the count
	/// is reached.
	/// </summary>
	/// <param name="At">Where <c>#q</c> was written, for a diagnostic; -1 for one the compiler made.</param>
	public sealed record Length(TextBinding Binding, int At = -1) : CountBound
	{
		public override string ToString()
		{
			return "#" + Binding.Name;
		}
	}
}

/// <summary>
/// The whole grammar after normalization: one node per rule, plus what was worked out
/// about them.
/// </summary>
sealed class RecognitionGraph(
	IReadOnlyList<RuleSymbol>                                    rules,
	IReadOnlyDictionary<RuleSymbol, Node>                        bodies,
	IReadOnlyDictionary<RuleSymbol, bool>                        nullable,
	IReadOnlyDictionary<RuleSymbol, IReadOnlyList<ResultMember>> results,
	IReadOnlyDictionary<RuleSymbol, string>                      types,
	IReadOnlyList<string>                                        cSharpImports,
	IReadOnlyList<Publication>                                   publications,
	IReadOnlyList<GramDiagnostic>                                diagnostics)
{
	/// <summary>
	/// The C# type a rule declared for itself with <c>: @T</c>, where one did. Written as
	/// the grammar wrote it: what it resolves to is C#'s business (§7.4).
	/// </summary>
	public IReadOnlyDictionary<RuleSymbol, string> Types { get; } = types;

	/// <summary>How the spellings in <see cref="Types"/> are read: the language the grammar was normalized for.</summary>
	public required ITargetLanguage Language { get; init; }

	/// <summary>
	/// The spellings in <see cref="Types"/> the host knows to be classes rather than structs
	/// (<see cref="ITargetLanguage.IsReferenceType"/>), arrays left out: a <c>T[]</c> is a
	/// class whatever <c>T</c> is. Empty where no host answered.
	/// </summary>
	public IReadOnlyCollection<string> ReferenceTypes { get; init; } = [];

	/// <summary>
	/// The spellings in <see cref="Types"/> that can be nothing already — <c>T?</c>, or the framework's
	/// <c>Nullable&lt;T&gt;</c> — which a value that may be absent is declared as, with no <c>?</c> added
	/// (<see cref="Emit.ResultTypes.Optional"/>).
	/// </summary>
	public IReadOnlyCollection<string> OptionalTypes { get; init; } = [];

	/// <summary>
	/// The spellings in <see cref="Types"/> a declaration wrote to be absent, <c>@T?</c>: an array of <c>T</c> takes a
	/// value of one only where it is not null (§4.1 case 2), and a construction from names makes the <c>T</c>.
	/// </summary>
	public IReadOnlyCollection<string> AbsentTypes { get; init; } = [];

	/// <summary>
	/// The spellings in <see cref="AbsentTypes"/> of a class that one sequence gathers beside the class itself: the values
	/// of both are kept in one table, the one of the class that may be absent, so that they are gathered in the order they
	/// were read.
	/// </summary>
	public IReadOnlyCollection<string> AbsentKeptWithClass { get; init; } = [];

	/// <summary>
	/// The rules whose generated type the grammar names by the rule's identifier — a rule typed by
	/// one, <c>Swapped : Pair</c>, and a construction of one, <c>=&gt; Pair(a, b)</c> — which that type
	/// therefore has to be called (GeneratedNames.NameClashes).
	/// </summary>
	public IReadOnlyCollection<RuleSymbol> NamedTypes { get; init; } = [];

	/// <summary>
	/// The string rules that are their own text and are typed only so that the names a guard of theirs reads are kept: a capture of
	/// one holds text, as a capture of any rule that builds nothing does.
	/// </summary>
	public IReadOnlyCollection<RuleSymbol> OwnText { get; init; } = [];

	/// <summary>
	/// The rules the compiler made for a part of another to give that part a value (the text a string matched, a rule read in
	/// place, a turn of a repetition), which the author did not write and is never told of by their own name.
	/// </summary>
	public IReadOnlyCollection<RuleSymbol> Made { get; init; } = [];

	/// <summary>Whether a capture of this rule holds the value it builds, rather than the text it matched.</summary>
	public bool BuildsValue(RuleSymbol rule)
	{
		return !OwnText.Contains(rule) && (Results[rule].Count > 0 || Types.ContainsKey(rule));
	}

	/// <summary>The grammar's <c>@using</c> directives, which the generated file needs.</summary>
	public IReadOnlyList<string> HostImports { get; } = cSharpImports;

	/// <summary>The grammar's <c>@using</c> aliases, which the generated file writes beside its imports.</summary>
	public IReadOnlyList<HostAlias> HostAliases { get; init; } = [];

	/// <summary>
	/// The <c>trivia</c> each rule sees, where it matches anything at all (§4.5).
	/// </summary>
	/// <remarks>
	/// Normalization inserts it between operands, which leaves the two ends of a whole
	/// parse: nothing precedes the first operand and nothing follows the last. Publication
	/// is where those are, so publication is where this is needed.
	/// </remarks>
	public IReadOnlyDictionary<RuleSymbol, Node> Trivia { get; init; } =
		new Dictionary<RuleSymbol, Node>();

	/// <summary>
	/// What a left-recursive rule was rewritten into (§4.3), for the rules that were.
	/// </summary>
	public IReadOnlyDictionary<RuleSymbol, Fold> Folds { get; init; } =
		new Dictionary<RuleSymbol, Fold>();

	/// <summary>Where each block binding was written, by its site (<see cref="Node.Block.Site"/>); a copy is where its original was.</summary>
	public IReadOnlyDictionary<int, Location> BlockAt { get; init; } = new Dictionary<int, Location>();

	/// <summary>The repetitions marked <c>recover</c>, by the repetition (§8.2).</summary>
	public IReadOnlyDictionary<Node, Recovery> Recoveries { get; init; } =
		new Dictionary<Node, Recovery>();

	/// <summary>
	/// The rules normalization made of a marked repetition that stood inside another one's element
	/// or synchronization (§8.2), each with where it was lifted from.
	/// </summary>
	public IReadOnlyDictionary<RuleSymbol, Lift> Lifted { get; init; } =
		new Dictionary<RuleSymbol, Lift>();

	/// <summary>
	/// The rules that come back to themselves past a prefix that may stand and that the rewrite of such a rule could
	/// not take, each told why (GRAM5021): a cycle through one is not told again (<see cref="Reentry.Check"/>).
	/// </summary>
	public IReadOnlyCollection<RuleSymbol> StandingRefused { get; init; } = [];

	/// <summary>
	/// The rules the rewrite of a rule that comes back to itself past a prefix that may stand made from it, each with that
	/// rule: generated names, which a message says as the rule the author wrote (<see cref="Written"/>).
	/// </summary>
	public IReadOnlyDictionary<RuleSymbol, RuleSymbol> SplitFrom { get; init; } = new Dictionary<RuleSymbol, RuleSymbol>();

	/// <summary>
	/// Why a rule that comes back to itself past a prefix that may stand, with something read after the call back, is
	/// read as it is written: what GRAM5021 says of a cycle through it (<see cref="Reentry.Check"/>).
	/// </summary>
	public IReadOnlyDictionary<RuleSymbol, string> StandingKept { get; init; } = new Dictionary<RuleSymbol, string>();

	/// <summary>The rules a split made a dispatch of, each with its body as it was before the split (<see cref="TriviaOverlap"/>).</summary>
	public IReadOnlyDictionary<RuleSymbol, Node> SplitWritten { get; init; } = new Dictionary<RuleSymbol, Node>();

	/// <summary>The rule a message names for <paramref name="rule"/>: the one the author wrote where a split made it.</summary>
	public RuleSymbol Written(RuleSymbol rule)
	{
		return SplitFrom.TryGetValue(rule, out var from) ? from : rule;
	}

	/// <summary>
	/// The body of a rule lifted out of another one's element, which keeps its captures in the slots
	/// of the rule it was lifted from (<see cref="Lift.Transparent"/>); null for every other rule.
	/// </summary>
	public Node? LiftedBody(RuleSymbol rule)
	{
		return Lifted.TryGetValue(rule, out var lift) && lift.Transparent && Bodies.TryGetValue(rule, out var body)
			? body
			: null;
	}

	/// <summary>
	/// The rule whose slots a rule's captures are kept in: the rule itself, or for one lifted out of
	/// an element, the rule the element is in, followed out through every such lift.
	/// </summary>
	public RuleSymbol ValueOwner(RuleSymbol rule)
	{
		while (Lifted.TryGetValue(rule, out var lift) && lift.Transparent)
			rule = lift.Parent;

		return rule;
	}

	/// <summary>The rule the author wrote, for a rule normalization lifted out of it.</summary>
	public RuleSymbol Origin(RuleSymbol rule)
	{
		return Lifted.TryGetValue(rule, out var lift) ? lift.Origin : rule;
	}

	/// <summary>
	/// What a rule's refusal says where that is not what the rule itself declared with
	/// <c>on fail</c> (§4) — a message a vanished rule left to the one that took its place.
	/// </summary>
	/// <remarks>
	/// Keyed by rule and not by node, deliberately. A node-keyed fact has to be carried by
	/// every pass that rebuilds a body — and hoisting, factoring and left recursion rebuild
	/// them without carrying anything, which they get away with because what they would drop
	/// is already spent by the time they run. A message is read at the very end, so it is
	/// kept where nothing rebuilds: <see cref="RuleSymbol.Declaration"/> carries what the
	/// author wrote through every clone, and this carries what
	/// <c>CollapseTransparent</c> handed on when a forwarder disappeared into its source.
	/// </remarks>
	public IReadOnlyDictionary<RuleSymbol, string> Says { get; init; } =
		new Dictionary<RuleSymbol, string>();

	/// <summary>
	/// The forwarding rules a node stands for, outermost first, where <c>CollapseTransparent</c>
	/// put the node in place of a call to one: the choice of its sources, framed by the rule, and
	/// each call to a source, framed by every forwarding rule on the way to it.
	/// </summary>
	/// <remarks>
	/// Read by a trace build only, which reports a frame of the forwarding rule around the node, so
	/// that a stack of rules shows the rule where the author wrote it. Keyed by node, and so carried
	/// by every pass that rebuilds a body after the collapse: through <c>Carry</c> where a pass
	/// carries everything, and on its own where a pass carries nothing else. A frame that does not
	/// survive to the emitter on the choice survives on the calls under it, which then each report
	/// the rule around themselves.
	/// </remarks>
	public IReadOnlyDictionary<Node, IReadOnlyList<RuleSymbol>> Forwarded { get; init; } =
		new Dictionary<Node, IReadOnlyList<RuleSymbol>>();

	/// <summary>
	/// The rule synthesized for a value-returning external recognizer (§7.1's third
	/// row), by the C# method name it wraps.
	/// </summary>
	/// <remarks>
	/// One rule per distinct method name, its body a <see cref="Node.External"/> with
	/// <see cref="Node.External.HasValue"/> set and its declared type in <see
	/// cref="Types"/> already — everything downstream (<c>BuildsValue</c>,
	/// <c>ValueRule</c>, materialization) sees an ordinary typed rule and needs no case
	/// of its own. This map is what tells the materializer to recover the value by
	/// re-invoking the method rather than by walking a <c>Construct</c> factory.
	/// </remarks>
	public IReadOnlyDictionary<RuleSymbol, string> Externals { get; init; } =
		new Dictionary<RuleSymbol, string>();

	/// <summary>
	/// The rules written with binding powers (§4.3.1), and the strength each alternative
	/// of such a rule may be entered at.
	/// </summary>
	/// <remarks>
	/// Being in here is the one thing that decides whether a rule's recognizer takes a
	/// strength to parse at. A rule of levels does not, which is every rule that does not
	/// say <c>&lt;&lt;</c> or <c>&gt;&gt;</c> — so a grammar that never reaches for
	/// binding powers is generated exactly as it was before they existed.
	/// </remarks>
	public IReadOnlyDictionary<RuleSymbol, IReadOnlyDictionary<Node, int>> Climbing { get; init; } =
		new Dictionary<RuleSymbol, IReadOnlyDictionary<Node, int>>();

	/// <summary>
	/// The strength each call to a climbing rule's own self parses its operand at.
	/// </summary>
	/// <remarks>
	/// The whole of the difference between the two markers: <c>&lt;&lt; n</c> records
	/// <c>n + 1</c>, so the same operator cannot appear in its own right operand and the
	/// grouping goes left; <c>&gt;&gt; n</c> records <c>n</c>, so it can, and the grouping
	/// goes right.
	/// </remarks>
	public IReadOnlyDictionary<Node, int> Powers { get; init; } = new Dictionary<Node, int>();

	/// <summary>
	/// What each alternative of a climbing rule leaves the next turn of its loop: the strength
	/// the call of the rule it read last was read at, or -1 where it did not end with one.
	/// </summary>
	/// <remarks>
	/// After an operand read at k, the loop takes only operators weaker than k: one at k or
	/// stronger, the operand would have taken itself, and taking it here once the operand gave
	/// it back reads the same text grouped the other way (§4.3.1). Keyed by the alternative —
	/// a base, or a tail the loop goes round with — and emitted only where a reading can give
	/// back or a guard can refuse a tail in one place and not another (<c>Machine.Ceils</c>).
	/// </remarks>
	public IReadOnlyDictionary<Node, int> Ceilings { get; init; } = new Dictionary<Node, int>();

	/// <summary>
	/// The climbing rules whose reader seals what it opened once it has answered: every reading of one but
	/// its first ends where a turn of its loop begins, and nothing that reads it outside its own operands can
	/// begin there (<c>GrammarNormalizer.CommitClimbCalls</c>).
	/// </summary>
	public HashSet<RuleSymbol> SealedClimbs { get; init; } = [];

	/// <summary>
	/// The choices (by their first alternative) and repetitions of the sealed climbs' bodies that need no way: those
	/// the proof walked, and none inside braces or a look (<c>GrammarNormalizer.Proved</c>).
	/// </summary>
	public HashSet<Node> SealedNodes { get; init; } = new(NodeIdentity.Instance);

	/// <summary>Every rule's lowered body, one node to a line.</summary>
	/// <remarks>
	/// <para>
	/// A node prints itself as the notation it came from, which reads well and is ambiguous
	/// about the one thing a lowering question usually turns on: <c>c: Call =&gt; (c)</c> is
	/// what both a construction around a capture and a capture around a construction print,
	/// and which of them it is decides where a factory belongs. So this prints the tree as a
	/// tree — the kind of every node, indented, with the one detail that tells one of that
	/// kind from another.
	/// </para>
	/// <para>
	/// Over <see cref="Node.Children"/>, which is where traversal is defined, so a node kind
	/// added later shows up here without anyone remembering to add it.
	/// </para>
	/// </remarks>
	public string Dump()
	{
		var text = new StringBuilder();

		foreach (var rule in Rules)
			text.Append(Dump(rule));

		return text.ToString();
	}

	/// <summary>The same for one rule, which is what a report about one rule can carry.</summary>
	public string Dump(RuleSymbol rule)
	{
		if (rule is null)
			throw new ArgumentNullException(nameof(rule));

		if (!Bodies.TryGetValue(rule, out var body))
			return rule.Name + ": (no body)\n";

		var text = new StringBuilder();

		text.Append(rule.Name).Append(':').Append('\n');
		Write(body, 1);

		return text.ToString();

		void Write(Node node, int depth)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Write(node, depth);

					return true;
				});

				return;
			}

			text.Append(' ', depth * 2).Append(node.GetType().Name);

			switch (node)
			{
				case Node.Capture(var name, _):    text.Append(" '").Append(name).Append('\''); break;
				case Node.Call(var called, _):     text.Append(' ').Append(called.Name); break;
				case Node.Construct(_, var how):   text.Append(" => ").Append(how); break;
				case Node.Repeat(_, var min, var max): text.Append(' ').Append(min).Append("..").Append(max?.ToString() ?? "*"); break;
				case Node.Bind(var binding, _, _): text.Append(" $").Append(binding.Name); break;
				case Node.Same(var binding, _):    text.Append(" $").Append(binding.Name); break;
				case Node.Counted(_, var min, var max): text.Append(' ').Append(min).Append("..").Append(max?.ToString() ?? "*"); break;
				case Node.Guard or Node.Literal or Node.Element or Node.External or Node.Marked:
					text.Append(' ').Append(node);
					break;

				// Its role and its site, which no message prints; then its opener, its role pattern, its body.
				case Node.Block(_, var role, _, _, var site): text.Append(' ').Append(role).Append(" #").Append(site); break;
				case Node.LineStep(var kind):                 text.Append(' ').Append(kind); break;
			}

			text.Append('\n');

			foreach (var child in node.Children)
				Write(child, depth + 1);
		}
	}

	public IReadOnlyList<RuleSymbol>             Rules       { get; } = rules;
	public IReadOnlyDictionary<RuleSymbol, Node> Bodies      { get; } = bodies;
	public IReadOnlyDictionary<RuleSymbol, bool> Nullable    { get; } = nullable;

	/// <summary>
	/// The same answer as a function, for the node walk that asks it.
	/// </summary>
	/// <remarks>
	/// Held rather than made at each call: <see cref="FirstSets.Nullable(Node, RecognitionGraph)"/>
	/// runs inside the emitter's analysis loops, and a closure per call there would be one
	/// allocation for every node of every rule.
	/// </remarks>
	internal Func<RuleSymbol, bool> RuleIsNullable =>
		_ruleIsNullable ??= called => Nullable.TryGetValue(called, out var yes) && yes;

	Func<RuleSymbol, bool>? _ruleIsNullable;
	public IReadOnlyList<GramDiagnostic>         Diagnostics { get; } = diagnostics;

	/// <summary>
	/// What is worth saying only about a grammar that is otherwise sound.
	/// </summary>
	/// <remarks>
	/// A rule nothing reaches (GRAM4018) is the one of these so far, and a declaration
	/// whose syntax did not come out can make one of any rule below it: what called it is
	/// the rule that broke. Held apart so the compiler can raise them where it already
	/// raises what §6.3 and the first sets have to say — after everything else, and only
	/// where nothing else went wrong (docs/internal/implementation.md §0).
	/// </remarks>
	public IReadOnlyList<GramDiagnostic> WhenSound { get; init; } = [];

	/// <summary>
	/// What each rule's value is made of: one member per capture name, in the order the
	/// notation writes them. Empty for a rule that captures nothing — its value is the
	/// text it matched (§4.1 case 4).
	/// </summary>
	public IReadOnlyDictionary<RuleSymbol, IReadOnlyList<ResultMember>> Results { get; } = results;

	/// <summary>The public API this grammar asked for — carried through unchanged (§6).</summary>
	public IReadOnlyList<Publication> Publications { get; } = publications;

	/// <summary>
	/// Whether reading <paramref name="rule"/> can reach a binding, a reference or a count by a
	/// length (<c>$q: X</c>, <c>$q</c>, <c>X{#q}</c>).
	/// </summary>
	/// <remarks>
	/// What the forms that read the input a window at a time ask before they offer themselves: a
	/// reference compares text bound earlier, and a window may have let it go. Answered from the
	/// set of rules that hold one, worked out once, so a grammar with none pays one walk. A rule
	/// holds one in its body or in the trivia it is given at the two ends of a parse, and what is
	/// reached is what <see cref="Reaches"/> says — the rules a reader form is compiled over, trivia
	/// and what a recovery skips to included. That is wider than what a parse runs: a rule only
	/// called is never read with the trivia of its own ends. It is the set a reference would have
	/// to be compiled in, though, so it is the set asked.
	/// </remarks>
	public bool ReachesBoundText(RuleSymbol rule)
	{
		if (rule is null)
			throw new ArgumentNullException(nameof(rule));

		_boundText ??= [.. Rules.Where(HoldsBoundText)];

		if (_boundText.Count == 0)
			return false;

		foreach (var reached in Reaches(rule))
			if (_boundText.Contains(reached))
				return true;

		return false;

		bool HoldsBoundText(RuleSymbol one)
		{
			return (Bodies.TryGetValue(one, out var body) && GrammarNormalizer.HoldsBoundText(body)) ||
				(Trivia.TryGetValue(one, out var trivia) && GrammarNormalizer.HoldsBoundText(trivia));
		}
	}

	HashSet<RuleSymbol>? _boundText;

	/// <summary>
	/// The C# type a grammar's own state is declared as, or null where it declares none.
	/// </summary>
	/// <remarks>
	/// <para>
	/// `context : @T`. The caller makes one and hands it to a publication; every `=>` and
	/// `when` that names `context` is passed it, and those that do not are not — the same
	/// rule the supplied names of §8.2 follow, and for the same reason.
	/// </para>
	/// <para>
	/// It is where a grammar keeps what the parse works out and the API has nowhere to
	/// hold: a table of names, the labels a jump goes to. Before it, a host had to keep
	/// that in a static field and make it thread-static to keep two parses apart — which
	/// also made it the host's job to clear between them, and forgetting is silent.
	/// </para>
	/// </remarks>
	/// <summary>
	/// Which names each embedded C# expression uses, keyed by the expression itself.
	/// </summary>
	/// <remarks>
	/// Empty where no scanner was supplied, and missing an entry for an expression that
	/// would not parse — both of which mean "ask the spelling instead", which is what
	/// everything did before there was a syntax tree to ask.
	/// </remarks>
	/// <summary>
	/// The rules whose value can be told where it was written: the values the host asked to be told
	/// their locations (<see cref="ITargetLanguage.IsLocated"/>).
	/// </summary>
	/// <remarks>
	/// Empty unless a grammar asked, and a grammar that does not ask is compiled exactly as
	/// it was: a recognizer wants no positions, and most grammars are recognizers. What they are
	/// told through is the host's shape, and the target language's to know.
	/// </remarks>
	public IReadOnlyCollection<RuleSymbol> Located { get; init; } = [];

	/// <summary>
	/// The rule each settled copy was made from: a copy of a rule ending in a run that gives characters
	/// back, called where nothing could take one (<c>GrammarNormalizer.SettleRunTails</c>). Empty where
	/// none was made.
	/// </summary>
	/// <remarks>
	/// The copy keeps the rule's declaration, so it is named as the rule is wherever a refusal or a
	/// trace names it; what counts entries to rules counts the copy's as the rule's (<see cref="Counted"/>).
	/// </remarks>
	public IReadOnlyDictionary<RuleSymbol, RuleSymbol> Settled { get; init; } = new Dictionary<RuleSymbol, RuleSymbol>();

	/// <summary>
	/// The rules a settled copy was made for whose own tail ends in a run with no upper bound that gave
	/// characters back, in the order they are declared: where the copies are not kept, a refusal inside a
	/// long run of one of them takes time quadratic in its length. Empty where none was made.
	/// </summary>
	public IReadOnlyList<RuleSymbol> SettledRuns { get; init; } = [];

	/// <summary>
	/// Each node of a settled copy, with the node it was copied or rebuilt from: followed to its end, the
	/// node of the rule's own body that stands where the copy's does. Empty where no copy was made.
	/// </summary>
	public IReadOnlyDictionary<Node, Node> SettledNodes { get; init; } = new Dictionary<Node, Node>();

	/// <summary>The node of a rule's own body a node of a settled copy stands for; the node itself for any other.</summary>
	public Node Original(Node node)
	{
		while (SettledNodes.TryGetValue(node, out var from))
			node = from;

		return node;
	}

	/// <summary>The rule a count of entries counts <paramref name="rule"/> as: the rule a settled copy was made from.</summary>
	public RuleSymbol Counted(RuleSymbol rule)
	{
		return Settled.TryGetValue(rule, out var from) ? from : rule;
	}

	/// <summary>
	/// Whether locations are decided per call rather than compiled in (<see cref="ITargetLanguage.LocationsPerCall"/>).
	/// </summary>
	/// <remarks>
	/// The constructions are then compiled as an unlocated grammar's are, and every call of
	/// one whose value is located is wrapped in an offer that tests the reading's
	/// <c>parserLocating</c> — the position the reading began at, or below nought where the
	/// call did not ask.
	/// </remarks>
	public bool LocationsPerCall => Language.LocationsPerCall;

	public IReadOnlyDictionary<string, IReadOnlyCollection<string>> FreeNames { get; init; } =
		new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);

	/// <summary>
	/// Whether <see cref="FollowSets"/> says that a <c>parse</c> is also read from a position,
	/// with anything after it, and not only to the end of input.
	/// </summary>
	/// <remarks>
	/// Experimental, and off unless asked for (<see cref="GramCompilerOptions.PositionalFollow"/>).
	/// Off, the rule is compiled against the end of input that only the whole forms demand, and a
	/// positional form can miss a reading the rule has; on, it gives the rule's first reading, at
	/// the price of the proofs the whole forms rest on.
	/// </remarks>
	public bool PositionalFollow { get; init; }

	/// <summary>
	/// Whether, with <see cref="PositionalFollow"/>, the positional end is also told apart from
	/// anything for the proofs that ask only whether what follows can fail
	/// (<see cref="FollowSets.Continuation.View"/>). Experimental, and off unless asked for
	/// (<see cref="GramCompilerOptions.PositionalFollowSplit"/>); without
	/// <see cref="PositionalFollow"/> it says nothing.
	/// </summary>
	public bool PositionalSplit { get; init; }

	/// <summary>
	/// Whether a run before a word literal may be proved never to give back by the look behind the
	/// literal begins with (<c>Determinism.BehindRefuses</c>); off unless the normalizer was asked for
	/// it, which the compiler is by default (<see cref="GramCompilerOptions.NarrowBehindWords"/>).
	/// </summary>
	public bool NarrowsBehind { get; init; }

	/// <summary>
	/// Whether a seam built of runs in braces is known to stop short only where such a run begins
	/// (<c>Determinism.Contained</c>). On wherever a graph is made, unless the normalizer was asked otherwise
	/// (<see cref="GramCompilerOptions.NarrowSeamStops"/>).
	/// </summary>
	public bool NarrowsSeamStops { get; init; } = true;

	/// <summary>
	/// Whether the rules read kinds: the syntactic half of a grammar cut in two
	/// (<see cref="LexicalSplit"/>), where a choice is decided by the token in front of it and
	/// nothing gives a turn back (docs/syntax.md §4).
	/// </summary>
	/// <remarks>
	/// Read where a proof differs between the alphabets: the contents of an atomic group over
	/// characters are told that nothing after the group can fail (<see cref="FollowSets.Continuation.Committed"/>),
	/// which over kinds is already so of everything, and said again would only change what the
	/// syntactic machine proves and so what it emits.
	/// </remarks>
	public bool OverKinds { get; init; }

	/// <summary>
	/// Whether the grammar names <c>eos</c>, so that its input is a sequence of segments, each read
	/// with the joiner after it (<see cref="GrammarNormalizer.Joiner"/>), and its publications take
	/// sequences and nothing else.
	/// </summary>
	public bool Segmented { get; init; }

	/// <summary>What each rule can begin with, once worked out. A memo, not model state.</summary>
	/// <remarks>
	/// Held here because it is a fact about this graph that costs a fixed point to find, and
	/// set once by <see cref="FirstSets"/> the first time anything asks. Set before that
	/// fixed point finishes, on purpose: a rule reached while its own answer is still being
	/// worked out has to read the estimate rather than start the walk again, which is the
	/// whole difference between a fixed point and the recursion it replaces.
	/// </remarks>
	internal IReadOnlyDictionary<RuleSymbol, FirstSets.First>? FirstByRule { get; set; }

	/// <summary>What may follow each rule, once worked out. A memo, not model state.</summary>
	/// <remarks>
	/// The same reasoning as <see cref="FirstByRule"/>: a fixed point over the whole graph,
	/// asked for by every machine a grammar compiles into — seven of them for T-SQL — and
	/// the same answer each time. Unlike that one it is set only once settled, because
	/// nothing asks for it while it is being worked out.
	/// </remarks>
	internal IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation>? FollowByRule { get; set; }

	/// <summary>
	/// Over kinds, the rules marked <c>?</c> that an atomic group reaches — called inside the
	/// braces, through any number of rules. Their follow is unknown (<see cref="FollowSets.Continuation.All"/>):
	/// no proof inside them settles a repetition or a choice against what follows, which is a
	/// stop the group commits whatever the composition says. Set by <see cref="FollowSets.Of"/>
	/// beside <see cref="FollowByRule"/>; the machines ask it where they expand such a rule
	/// in place.
	/// </summary>
	internal HashSet<RuleSymbol>? UnsureFollows { get; set; }

	/// <summary>
	/// How many times working out <see cref="FollowByRule"/> walked a rule's body: once for every
	/// rule, and once more for each time what may follow it grew. The work the fixed point did, which
	/// a test holds to its bound.
	/// </summary>
	internal int FollowWalks { get; set; }

	/// <summary>Whether <see cref="FirstByRule"/> has stopped growing.</summary>
	/// <remarks>
	/// Not the same as its being there: it is set before its fixed point begins, so that a rule
	/// reached mid-way reads the estimate, and an answer worked out from an estimate is not one
	/// to keep.
	/// </remarks>
	internal bool FirstSettled { get; set; }

	/// <summary>
	/// A rule of the loop that went round, coming back to a state it had been in, while
	/// <see cref="FirstByRule"/> was worked out; null where it settled (<c>FirstSets.ByRule</c>).
	/// </summary>
	internal RuleSymbol? FirstUnsettled { get; set; }

	/// <summary>What each node can begin with, once the rules have settled. A memo, not model state.</summary>
	/// <remarks>
	/// The emitter asks it of the same nodes over and over — of a repetition's body for every
	/// continuation it is compiled against, twice in one expression in places — and each answer
	/// was a walk that built and merged lists of ranges again. By identity, because a node is a
	/// record and two equal nodes are still two places in the grammar.
	/// </remarks>
	internal Dictionary<Node, FirstSets.First>? FirstByNode { get; set; }

	/// <summary>
	/// What each repetition the bodies hold can have standing right before it, or null where that is
	/// not known. A memo, not model state, and by identity for the reason <see cref="FirstByNode"/> is
	/// (<c>Determinism.Before</c>).
	/// </summary>
	internal Dictionary<Node, FirstSets.First?>? BeforeRepeat { get; set; }

	ContinuationCache? _continuations;
	int _uncachedContinuations = 256;

	// Small grammars finish without allocating contextual dictionaries. Estimates
	// read while FIRST is still growing must never enter this cache.
	internal ContinuationCache? Continuations => !FirstSettled ? null :
		_continuations ?? (_uncachedContinuations-- > 0 ? null : _continuations = new ContinuationCache());

	public string? Context { get; init; }

	/// <summary>
	/// Whether the context can be put back as it was — a <c>Mark()</c> and a <c>Rollback</c> of
	/// what it returns — so that a refused input can be read a second time over it (§7.7).
	/// </summary>
	public bool ContextRewinds { get; init; }

	/// <summary>
	/// The <c>context</c> contract a rule's own code was written against, or null.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Context"/> is the effective type — what a publication takes and what the
	/// caller hands over. This is the type the rule's own <c>when</c> and <c>=&gt;</c> see it
	/// through, which is whatever the grammar that declared the rule named. They differ only
	/// where one grammar includes another: the included rules keep the contract they were
	/// compiled against, and the including grammar may strengthen the effective type without
	/// changing what they mean (docs/internal/next.md, "Decided: `context` is a contract").
	/// </para>
	/// <para>
	/// Derived from where the rule was declared rather than recorded against the rule, which
	/// is what makes it survive every clone: specialization keeps a clone in its original's
	/// namespace — all four places that make one do — so there is nothing here to hand on and
	/// nothing to forget handing on.
	/// </para>
	/// </remarks>
	public string? ContextOf(RuleSymbol rule)
	{
		if (rule is null)
			throw new ArgumentNullException(nameof(rule));

		for (var ns = rule.Namespace; ns is not null; ns = ns.Parent)
			if (ns.Context is { } declared)
				return Written(declared);

		return Context;
	}

	/// <summary>
	/// A context's type as every signature writes it: nullable where the grammar wrote it so
	/// (<c>context : @Names?</c>), so that a caller may hand over none and the parse does not refuse it.
	/// </summary>
	internal static string? Written(TypeRef? context)
	{
		if (context is null)
			return null;

		return context.IsOptional ? context.Name + "?" : context.Name;
	}

	/// <summary>
	/// The C# type every <c>with state</c> mark is written in, or null where none is
	/// declared (§7.8).
	/// </summary>
	/// <remarks>
	/// Marks are not variables and this is not their name: they are values of one type, laid
	/// over an operand's extent, and a factory that names <c>parserState</c> is handed the
	/// ones standing over it, outermost first. Which of them a hook means is the hook's to
	/// decide — it scans from the end for the nearest value of its own concern, and walks
	/// past everything belonging to another.
	/// </remarks>
	public string? State { get; init; }

	public bool HasErrors => Diagnostics.Count > 0;

	/// <summary>
	/// A rule as the parts it is read in, which is what a streamed parse runs one at a
	/// time and what the analysis of §6.3 measures one at a time.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One line of it matters: a rule that builds a sequence (§4.1 case 2) has a <c>=&gt;</c>
	/// wrapped round its whole body, and a body that is not unwrapped is one part — itself.
	/// The analysis then measures a whole feed against one window and says it cannot be
	/// streamed, while the emitter, which did unwrap, streams it. Both read this now, so
	/// the two cannot answer differently.
	/// </para>
	/// <para>
	/// What each side makes of the parts is its own: the analysis asks how much input each
	/// may hold, the emitter asks which are rules it can hand back one at a time.
	/// </para>
	/// </remarks>
	public IReadOnlyList<Node> PartsOf(RuleSymbol rule)
	{
		var body = Bodies[rule];

		if (body is Node.Construct(var built, _))
			body = built;

		return body is Node.Sequence(var sequence) ? sequence : [body];
	}

	/// <summary>
	/// The rules that can reach themselves through calls, directly or round a cycle.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What it decides is how a call is executed. A rule outside every cycle can be
	/// compiled into its caller — the expansion terminates, because the call graph beneath
	/// it is a DAG — and a call that becomes ordinary control flow costs no frame, no arena
	/// entry and no dispatch. A rule inside one has to keep the frame, since the only bound
	/// on its depth is the input.
	/// </para>
	/// <para>
	/// Computed once and cached: it is a property of the graph, and the emitter asks about
	/// it at every call site.
	/// </para>
	/// </remarks>
	public IReadOnlyCollection<RuleSymbol> Recursive => field ??= FindRecursive();

	/// <summary>
	/// Which rule calls which, worked out once for everything that asks.
	/// </summary>
	/// <remarks>
	/// Internal because it is a fact about this graph rather than part of what a grammar
	/// means, and shared because the alternative is what was here before: the same edges
	/// rebuilt by whoever needed them, each with its own idea of what a cycle is.
	/// </remarks>
	internal CallGraph Calls => field ??= new CallGraph(Rules, Called);

	Dictionary<RuleSymbol, HashSet<RuleSymbol>>? _reachable;

	/// <summary>Cached publication reachability, including each rule's trivia. Treat the result as read-only.</summary>
	internal HashSet<RuleSymbol> Reaches(RuleSymbol? root)
	{
		if (root is not null && _reachable is not null && _reachable.TryGetValue(root, out var cached))
			return cached;

		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		if (root is not null)
			pending.Push(root);

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!seen.Add(rule))
				continue;

			foreach (var body in ReachableBodies(rule))
				Walk(body);
		}

		if (root is not null)
			(_reachable ??= [])[root] = seen;

		return seen;

		// A repetition marked `recover` reads its synchronization as much as its body: a rule
		// called only from there is reached, and every question asked of what a publication
		// reaches - the rules a machine is made of, whether any of them looks behind - asks it.
		void Walk(Node body)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Walk(body);

					return true;
				});

				return;
			}

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (node is Node.Call(var called, _))
					pending.Push(called);

				if (Recoveries.TryGetValue(node, out var recovery))
					Walk(recovery.Sync);
			}
		}

		IEnumerable<Node> ReachableBodies(RuleSymbol rule)
		{
			if (Bodies.TryGetValue(rule, out var body))
				yield return body;

			if (Trivia.TryGetValue(rule, out var trivia))
				yield return trivia;
		}
	}

	IEnumerable<RuleSymbol> Called(RuleSymbol rule)
	{
		if (!Bodies.TryGetValue(rule, out var body))
			yield break;

		// A synchronization is read by the rule as its body is (NodeWalk.Reading), so a rule called
		// only from one is called.
		foreach (var node in NodeWalk.Reading(body, this))
			if (node is Node.Call(var target, _))
				yield return target;
	}

	HashSet<RuleSymbol> FindRecursive()
	{
		var recursive = new HashSet<RuleSymbol>();

		// A component of more than one rule is a cycle by construction, and a rule that
		// calls itself is one a component of a single rule cannot show. That is the whole
		// of it — where this used to walk from every rule looking for a way back to itself,
		// which is the same answer worked out once per rule instead of once per grammar.
		foreach (var rule in Rules)
			if (Calls.Recurses(rule))
				recursive.Add(rule);

		return recursive;
	}

	/// <summary>
	/// Every node this graph says something about that is no longer in it, named. Empty
	/// for a graph that holds together, which is every graph this compiler should build.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Three of the maps here are keyed by a node's identity — a repetition recovers, a
	/// call parses at a strength, a construction may refuse — and normalization rewrites
	/// nodes. Rewrite one that is a key and the entry is still in the map, still keyed by
	/// the node that was replaced, and nothing reads it again: the <c>recover</c> quietly
	/// stops recovering, and the grammar still compiles.
	/// </para>
	/// <para>
	/// That has happened once already, when sequence results began rewriting repetitions.
	/// It is not a class of bug that can be found by reading, because the symptom is a
	/// missing effect rather than a wrong one — so it is stated here instead, and the
	/// tests hold every grammar they build to it.
	/// </para>
	/// </remarks>
	public IReadOnlyList<string> Orphans()
	{
		var live = NodeWalk.ByIdentity(NodeWalk.Descendants(Reachable()));
		var lost = new List<string>();

		foreach (var node in Recoveries.Keys)
			Check(node, "recover");

		foreach (var node in Powers.Keys)
			Check(node, "binding power");

		foreach (var node in Ceilings.Keys)
			Check(node, "ceiling");

		foreach (var levels in Climbing)
			foreach (var node in levels.Value.Keys)
				Check(node, $"strength in {levels.Key.Name}");

		return lost;

		void Check(Node node, string what)
		{
			if (!live.Contains(node))
				lost.Add($"{what}: {node}");
		}
	}

	/// <summary>
	/// The trees a parse actually runs: the rules, plus what left recursion left behind
	/// and the trivia the ends of a parse are given.
	/// </summary>
	IEnumerable<Node> Reachable()
	{
		foreach (var body in Bodies.Values)
			yield return body;

		foreach (var fold in Folds.Values)
			yield return fold.Loop;

		foreach (var trivia in Trivia.Values)
			yield return trivia;
	}

	/// <summary>
	/// One rule per line, rendered back into notation.
	/// </summary>
	/// <remarks>
	/// Rendering the normalized form as text is what makes a normalization regression
	/// legible: a test states the grammar as written and the grammar as normalized, and
	/// a diff between them says exactly which fold changed. Roc's macro tested itself
	/// this way and it is the one thing from that project that transfers unchanged.
	/// </remarks>
	public override string ToString()
	{
		var text = new StringBuilder();

		foreach (var rule in Rules)
			text.Append(rule.Name).Append(" = ").AppendEndingWith(Bodies[rule].ToString());

		foreach (var publication in Publications)
			text.Append("publish ").AppendEndingWith(publication.ToString());

		foreach (var diagnostic in Diagnostics)
			text.AppendEndingWith(diagnostic.ToString());

		return text.ToString().TrimEnd();
	}
}
