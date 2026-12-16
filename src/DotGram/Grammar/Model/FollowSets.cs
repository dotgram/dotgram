using System;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// What can come after a rule, wherever it is called from.
/// </summary>
/// <remarks>
/// <para>
/// A rule is compiled once and called from everywhere, so what follows it is not a property
/// of the rule but of the place — and the compiler, having one rule and many places, has to
/// answer for all of them at once. Without that answer everything at the end of a rule's
/// body is compiled as though anything at all might come next, which is what makes a
/// repetition there keep its ways back: it cannot be shown that nothing would ever come for
/// them.
/// </para>
/// <para>
/// The answer is the union over the call sites, and it is circular — what follows a rule
/// depends on what follows the rules that call it, and a grammar may call round in a ring.
/// So it is computed as a fixed point: start with what the publications say, go round adding
/// what each call site contributes, and stop when a round adds nothing.
/// </para>
/// <para>
/// A published rule is where the answer comes from rather than where it is needed. A
/// <c>parse</c> reads the whole input, so after its root there is the end of the text and
/// nothing else — a fact, and the strongest one here. A <c>yield</c> hands its elements out
/// one at a time, each read from where the last one ended: what comes after one of them is the
/// next element, the end of the text, or nothing where the caller stops enumerating, and
/// nothing the element could be asked to give back to. So after its root there is anything to
/// the questions of where a continuation can begin, and a stop to the proofs that ask only
/// whether what follows can fail (<see cref="Continuation.View"/>) — not <em>nothing</em>,
/// which says that no continuation can begin at all and lets an optional at the end of the
/// element drop its skip, nor <em>the end</em>, which a caller that stops early never reaches.
/// A <c>find</c> may stop anywhere, so after its root there is anything — whether it, too,
/// could say nothing is a question nobody has worked through, and an unexamined <c>None</c>
/// there would be quiet daring rather than knowledge. A rule published several ways gets all
/// of them, which is the widest.
/// </para>
/// </remarks>
static class FollowSets
{
	/// <summary>
	/// What can follow, seen twice: as it stands, and past the seam.
	/// </summary>
	/// <param name="Plain">What the continuation can begin with, as ever.</param>
	/// <param name="AfterSeam">
	/// What the continuation can begin with once a leading application of the namespace's
	/// trivia has consumed what it consumes. §4.5 puts that application at the head of
	/// every spaced seam, so a repetition whose turns lead with the trivia and the
	/// continuation behind it both start by reading the same run of it — and the question
	/// that decides whether a turn could instead have been the continuation is asked of
	/// what each reads <em>next</em>. Compared plainly the two overlap on the trivia itself
	/// and the comparison says nothing.
	/// </param>
	/// <param name="Lead">
	/// What the continuation begins to <em>consume</em> with, as a node rather than as
	/// characters: the half of the question characters cannot answer. A turn led by
	/// <c>?!X</c> begins only where <c>X</c> failed, so a continuation that is <c>X</c>
	/// cannot match there however much their first sets overlap — and
	/// <c>' '* &amp; '|' &amp; ' '*</c> overlaps a turn of <c>(?!Sep &amp; any)+</c> on the
	/// space, honestly and uselessly. Unknown wherever it is not worked out, which is what
	/// <c>default</c> is, so a continuation built anywhere that has not thought about this
	/// claims nothing.
	/// </param>
	public readonly record struct Continuation(
		FirstSets.First Plain, FirstSets.First AfterSeam, Lead Lead = default)
	{
		public static readonly Continuation All  = new(FirstSets.First.All, FirstSets.First.All, Lead.Unknown);
		public static readonly Continuation None = new(FirstSets.First.None, FirstSets.First.None, Lead.Nothing);
		public static readonly Continuation End  = new(FirstSets.First.End, FirstSets.First.End, Lead.Ending);

		/// <summary>
		/// A reading from a position stops here and nothing else follows: the view a positional
		/// entry is given where the split was asked for (<see cref="Taught"/>).
		/// </summary>
		internal static readonly Continuation Stop = new(FirstSets.First.Stop, FirstSets.First.Stop, Lead.Nothing);

		/// <summary>
		/// The end of something whose first reading is the only one asked for: a look's body, an
		/// atomic group's contents, a yielded element. Anything may stand after it, and nothing
		/// after it can fail and ask it back for another reading, which is the stop the view says.
		/// </summary>
		/// <remarks>
		/// Not <see cref="None"/>, which says that nothing can begin there. Past a part that can
		/// refuse while reading nothing — <c>?!'{'</c> at the end of <c>?!(Word &amp; ?!'{')</c> —
		/// that composes to what the part reads and nothing else, so a repetition before it was
		/// taken as never giving back, and the body's shorter readings were never tried; an
		/// optional at the end kept no way back to its skip. The stop composes past a refusal to
		/// what the refusal lets through (<see cref="FirstSets.Past"/>).
		/// </remarks>
		internal static readonly Continuation Sealed = All with { View = new Split(Stop) };

		/// <summary>
		/// What the proofs that ask only whether what follows can <em>fail</em> may read instead of
		/// this, or null where they read this.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A <c>parse</c> read from a position demands nothing after the rule, so what follows it is
		/// anything — and that is what the three halves above say where the build asks for the
		/// positional follow: whatever reads them is told the truth for every question. One question
		/// is answered better by a stop than by anything. A repetition keeps its ways back for a
		/// continuation that fails after it and would succeed at an earlier turn; a continuation
		/// that is nothing but the stop never fails, so nothing is ever asked back for it. The view
		/// says that: the stop as <see cref="FirstSets.First.Stops"/> beside what the other ways
		/// begin with, so that a proof which held against the end of input holds against it.
		/// </para>
		/// <para>
		/// Only where nothing that can refuse stands between: past a look or a guard the stop is
		/// anything (<see cref="FirstSets.Past"/>). And only for that question: whether what follows
		/// can <em>begin</em> somewhere — a skip not kept because the continuation could not have
		/// started where the body did — is answered by the halves above, where the stop is anything.
		/// So nothing reads this unless it was written to, and built anywhere else a continuation
		/// has none: what was not thought about sees what the positional follow says.
		/// </para>
		/// </remarks>
		internal Split? View { get; init; }

		/// <summary>The view where there is one, and this where there is not (<see cref="View"/>).</summary>
		internal Continuation Taught => View?.Value ?? this;

		/// <summary>
		/// The view as a proof that changes which reading comes first reads it: a stop in it is
		/// anything (<see cref="Taught"/>).
		/// </summary>
		/// <remarks>
		/// A stop says that nothing after it can fail and ask for another reading, which is all a
		/// proof that keeps the first reading needs. Sharing an operand two alternatives begin with
		/// changes which reading is first: the alternatives try every tail at the operand's first
		/// reading before the next, the shared form takes the operand's own reading and then
		/// chooses. Where a stop is — the end of an atomic group — whichever reading comes first is
		/// kept, so the operand needs one reading whatever stands there. Past a refusal the stop is
		/// already what the refusal lets through (<see cref="FirstSets.Past"/>), which holds every
		/// reading the refusal itself does not refuse.
		/// </remarks>
		internal Continuation Reordering
		{
			get
			{
				var taught = Taught;

				return taught.Plain.Stops || taught.AfterSeam.Stops ? All : taught;
			}
		}

		/// <summary>
		/// Over kinds, the end of a choice that is read as braced (<c>Machine.Stands</c>) as it composes
		/// back to here: a stop where that end may stand next with nothing that refuses between, or null
		/// where no such end is ahead.
		/// </summary>
		/// <remarks>
		/// Not the view, which every proof that asks whether what follows can fail reads: over kinds those
		/// see the continuation as it stands (<c>Machine.Commits</c>). Only <see cref="MayStop"/> reads this.
		/// </remarks>
		internal Split? KeptEnd { get; init; }

		/// <summary>
		/// Whether the end of something that keeps its first reading — braces, a positional parse, over
		/// kinds a choice read as braced — may stand next with nothing that refuses between
		/// (<see cref="Taught"/> or <see cref="KeptEnd"/> stops).
		/// </summary>
		/// <remarks>
		/// Asked only by the settled optional's entry, which drops the skip where what follows cannot
		/// begin on the character that entered the body. That reasoning needs a failure of the body to
		/// land where the skip's would. Where such an end may stand next, the skip holds up to that end
		/// and is kept, so what follows refusing goes back past it. A failure of the body instead goes
		/// back to a way inside: inside braces, the next alternative the braces never reach. Over kinds a
		/// choice keeps the first alternative that matches (§4), so the end of each is such an end.
		/// </remarks>
		internal bool MayStop => Taught.Plain.Stops || KeptEnd is { } kept && kept.Value.Plain.Stops;

		/// <summary>The three halves alone, without a view or a kept end.</summary>
		internal Continuation Surface => View is null && KeptEnd is null ? this : this with { View = null, KeptEnd = null };

		/// <summary>
		/// What the continuation can begin with where the character before it is one of
		/// <see cref="Behind"/>; null where nothing more is said than <see cref="Plain"/> does.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A word literal under <c>wordboundary</c> refuses where the character before it continues a
		/// word (§4.6). So a continuation that reads one, <c>("on" &amp; "fail" &amp; String)? &amp; '='</c>,
		/// begins with the literal's <c>o</c> only where no word character stands before it, and a run
		/// of word characters handing one back always leaves one there: given back to, it can begin
		/// only with <c>=</c>. The plain half has to admit the <c>o</c>, since it does not know what
		/// stands before; this half says what is left of it when that is known.
		/// </para>
		/// <para>
		/// Worked out for the plain half alone, over characters (<see cref="Behind"/>), and only where
		/// the literal stands in the continuation itself: a rule called there answers with its first
		/// set, whatever it begins with. Null wherever it is not worked out, which claims nothing.
		/// </para>
		/// </remarks>
		internal FirstSets.First? BeginsBehind { get; init; }

		/// <summary>
		/// The characters that, standing right before the continuation, leave it only what
		/// <see cref="BeginsBehind"/> says it can begin with: every look behind a way into it begins
		/// with refuses each of them. Null where there is none, which is every character with
		/// nothing narrowed.
		/// </summary>
		internal FirstSets.First? Behind { get; init; }

		/// <summary>What the continuation can begin with after a character of <see cref="RefusedBehind"/>.</summary>
		internal FirstSets.First BeginsAfterRefused => BeginsBehind ?? Plain;

		/// <summary>The characters <see cref="BeginsAfterRefused"/> is told for: all of them where nothing is narrowed.</summary>
		internal FirstSets.First RefusedBehind => Behind ?? FirstSets.First.All;

		/// <summary>
		/// This continuation, beginning with <paramref name="begins"/> where one of
		/// <paramref name="behind"/> stands before it; nothing narrowed where that says nothing
		/// a proof could use.
		/// </summary>
		/// <remarks>
		/// What it begins with behind a word is a narrowing of what it begins with at all, and is
		/// kept inside <see cref="Plain"/>: then forgetting the narrowing, which <see cref="Or"/>
		/// does where nothing a proof could use is left of it, says no less than the narrowing did,
		/// and the join stays above both of its operands (<see cref="Covers"/>).
		/// </remarks>
		internal Continuation NarrowedBehind(FirstSets.First begins, FirstSets.First behind)
		{
			if (!Plain.Covers(begins))
				begins = begins.And(Plain);

			return !behind.IsKnown || begins.Anything || begins.Stops
				? this with { BeginsBehind = null, Behind = null }
				: this with { BeginsBehind = begins, Behind = behind };
		}

		public Continuation Or(Continuation other)
		{
			var joined = new Continuation(Plain.Or(other.Plain), AfterSeam.Or(other.AfterSeam), Lead.Or(other.Lead));

			if (Behind is not null || other.Behind is not null)
				joined = joined.NarrowedBehind(
					BeginsAfterRefused.Or(other.BeginsAfterRefused), RefusedBehind.And(other.RefusedBehind));

			if (KeptEnd is not null || other.KeptEnd is not null)
				joined = joined with { KeptEnd = new Split((KeptEnd?.Value ?? Surface).Or(other.KeptEnd?.Value ?? other.Surface)) };

			return View is null && other.View is null
				? joined
				: joined with { View = new Split(Taught.Or(other.Taught)) };
		}

		/// <summary>
		/// Whether this already says everything that one does: the order the fixed point in
		/// <see cref="Settle"/> climbs, and stops climbing where a contribution adds nothing.
		/// </summary>
		/// <remarks>
		/// <para>
		/// It has to agree with <see cref="Or"/>: the join covers both of what it joins, and this
		/// says no more than what each character before the continuation lets it begin with. A join
		/// that absorbs a contribution and an order that says the contribution is still news send
		/// the walk round for ever. They parted over the narrowing behind a word. The join forgets a narrowing
		/// nothing can use — what it begins with grown to anything, or two narrowings behind no
		/// character in common — and the order compared the narrowings as they were written, so a
		/// rule whose follow had forgotten one was never covered by a contribution that carried one.
		/// <c>wordboundary</c>, a look at a recursive rule and a word literal after the call back
		/// were enough.
		/// </para>
		/// <para>
		/// So the narrowing is compared by what it says for each character that may stand before
		/// the continuation: what it may begin with there (<see cref="BeginsAfterRefused"/> for a
		/// character of <see cref="RefusedBehind"/>, <see cref="Plain"/> for any other), held to
		/// cover the other's, region by region. With the join an upper bound in that order, every
		/// change a contribution makes is a step up a lattice of finite height, and the walk ends.
		/// </para>
		/// </remarks>
		public bool Covers(Continuation other)
		{
			return Plain.Covers(other.Plain) && AfterSeam.Covers(other.AfterSeam) && Lead.Covers(other.Lead) &&
				CoversBehind(other) &&
				(View is null && other.View is null || Taught.Covers(other.Taught));
		}

		/// <summary>
		/// Whether, for every character that may stand before the continuation, this may begin with
		/// everything that one may begin with there (<see cref="Covers"/>). Where neither stands
		/// behind a narrowed character, the plain halves say it, and they are compared beside this.
		/// </summary>
		bool CoversBehind(Continuation other)
		{
			if (Behind is null && other.Behind is null)
				return true;

			var mine   = RefusedBehind;
			var theirs = other.RefusedBehind;

			// Behind a character both narrow, behind one only this narrows, and behind one only
			// that narrows: each region holds, or is empty.
			return (!mine.Overlaps(theirs) || BeginsAfterRefused.Covers(other.BeginsAfterRefused)) &&
				(theirs.Covers(mine) || BeginsAfterRefused.Covers(other.Plain)) &&
				(mine.Covers(theirs) || Plain.Covers(other.BeginsAfterRefused));
		}

		/// <summary>
		/// The same shape given to the halves and to the view: what a turn is followed by, built
		/// from what the repetition is followed by, keeps the stop the repetition's follow had.
		/// </summary>
		internal Continuation Map(Func<Continuation, Continuation> shape)
		{
			var surface = shape(Surface);

			if (KeptEnd is { } kept)
				surface = surface with { KeptEnd = new Split(shape(kept.Value)) };

			return View is null ? surface : surface with { View = new Split(shape(View.Value)) };
		}

		/// <summary>
		/// This continuation, told to a rule that peels a different seam: past it, anything. What it
		/// begins with behind a word is the plain half's, and travels with it.
		/// </summary>
		internal Continuation Unseamed()
		{
			var plain = new Continuation(Plain, FirstSets.First.All)
			{
				BeginsBehind = BeginsBehind,
				Behind       = Behind,
				KeptEnd      = KeptEnd is { } kept ? new Split(new Continuation(kept.Value.Plain, FirstSets.First.All)) : null,
			};

			return View is null
				? plain
				: plain with
				{
					View = new Split(new Continuation(View.Value.Plain, FirstSets.First.All)
					{
						BeginsBehind = View.Value.BeginsBehind,
						Behind       = View.Value.Behind,
					}),
				};
		}

		/// <summary>
		/// This continuation as the contents of an atomic group see it: what follows the group may
		/// begin as it did, and none of it can fail and ask the contents back for another reading —
		/// the group commits its first reading, so the view is the stop (<see cref="Sealed"/>).
		/// </summary>
		/// <remarks>
		/// Told to the contents and not merely to the proofs at the group's end: a repetition that
		/// gives back for a guard inside the group, <c>{ 'a' &amp; c: 'b'* &amp; when @(c.Length == 0)
		/// | "ab" }</c> on <c>ab</c>, reads <c>a</c> as the group's first reading, and what follows the
		/// group refusing there is not a way to the next alternative. Handed the group's continuation
		/// as it stood, the run was proved never to give back against what followed the group, read
		/// the <c>b</c>, failed the guard, and the second alternative was read as if the group had
		/// never succeeded.
		/// </remarks>
		internal Continuation Committed()
		{
			return Surface with { View = new Split(Stop) };
		}
	}

	/// <summary>A continuation held by reference, where another one keeps it as its view.</summary>
	internal sealed class Split(Continuation value)
	{
		public Continuation Value { get; } = value;
	}

	/// <summary>
	/// The node a continuation begins to consume with, joined over the places it can have
	/// come from: nothing yet, the end of the input, one named rule, one literal, or unknown.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A lattice and not a guess. <c>default</c> is unknown — the top, which claims nothing —
	/// so a <see cref="Continuation"/> put together by code that has never heard of this is
	/// as safe as it was. <see cref="Nothing"/> is the bottom, what a continuation that
	/// cannot be entered at all carries, and it is what lets a choice join its alternatives
	/// starting from <see cref="Continuation.None"/> without poisoning the answer.
	/// </para>
	/// <para>
	/// Two leads that are not the same node join to unknown, because the question this
	/// answers — is every way into the continuation the very thing a look refused? — has no
	/// answer once there are two of them. A rule and a literal are the only keys kept: they
	/// are what a negative look is written over, and an element written twice is two nodes
	/// that no comparison of identity would call equal anyway.
	/// </para>
	/// </remarks>
	public readonly record struct Lead
	{
		readonly byte _kind;

		Lead(byte kind, RuleSymbol? rule, string? literal, bool ends, string? padding = null, bool still = false, bool ignoreCase = false)
		{
			_kind      = kind;
			Rule       = rule;
			Literal    = literal;
			Ends       = ends;
			Padding    = padding;
			Still      = still;
			IgnoreCase = ignoreCase;
		}

		/// <summary>The rule a continuation leading with a call names, where it leads with one.</summary>
		public RuleSymbol? Rule { get; }

		/// <summary>The text a continuation leading with a literal reads, where it leads with one.</summary>
		public string? Literal { get; }

		/// <summary>
		/// Whether that literal matches without regard to case (<c>'s'i</c>), and so matches more
		/// than its text: <c>'s'i</c> reads an <c>S</c> a look for <c>'s'</c> did not refuse.
		/// </summary>
		public bool IgnoreCase { get; }

		/// <summary>Whether the end of the input is one of the ways in.</summary>
		public bool Ends { get; }

		/// <summary>
		/// The characters a way in may read first, one at a time, before it begins to consume with
		/// the rule, the literal or the end: optional padding, <c>' '* &amp; ('|' | eof)</c>. Null
		/// where no way in reads any. Kept as the ranges' bounds in pairs, sorted and merged, so
		/// that two leads that pad alike are equal.
		/// </summary>
		/// <remarks>
		/// Only a repetition of one character class with no minimum is padding: it can read none
		/// of it, or any of it, and nothing else. What is proved over it is
		/// <see cref="Determinism.SettlesPaddedRun"/>'s; <see cref="Refuses"/> claims nothing of a
		/// padded lead, which was unknown before padding was followed.
		/// </remarks>
		public string? Padding { get; }

		/// <summary>
		/// Whether something that consumes nothing but can refuse — a guard, a selector, a look —
		/// stands in front of the node the lead names. Read only where there is padding: a way in
		/// that pads and then asks such a thing is not one <see cref="Determinism.SettlesPaddedRun"/>
		/// reasons about.
		/// </summary>
		public bool Still { get; }

		/// <summary>Nothing is known: the top of the lattice, and what <c>default</c> is.</summary>
		public static readonly Lead Unknown = default;

		/// <summary>There is no way in at all: the bottom, which joins with anything to it.</summary>
		public static readonly Lead Nothing = new(1, null, null, false);

		/// <summary>The end of the input, and nothing else.</summary>
		public static readonly Lead Ending = new(2, null, null, true);

		/// <summary>A continuation that begins by calling one named rule.</summary>
		public static Lead Calling(RuleSymbol rule)
		{
			return new(2, rule, null, false);
		}

		/// <summary>A continuation that begins by reading one literal.</summary>
		public static Lead Reading(string literal, bool ignoreCase = false)
		{
			return new(2, null, literal, false, ignoreCase: ignoreCase);
		}

		public bool IsUnknown => _kind == 0;

		public bool IsNothing => _kind == 1;

		/// <summary>The join: what is known of two ways in at once.</summary>
		public Lead Or(Lead other)
		{
			if (IsNothing)  return other;
			if (other.IsNothing) return this;
			if (IsUnknown || other.IsUnknown) return Unknown;

			// Either may pad: the join pads with what either does, and is still where either is.
			var padding = Pad(Padding, other.Padding);
			var still   = Still || other.Still;

			// The end joins with a node rather than fighting it: a continuation may be the
			// end of the input or that one rule, which is the shape `(Separator | eof)` has.
			// The same literal read with and without regard to case is read without: the wider.
			if (ReferenceEquals(Rule, other.Rule) && string.Equals(Literal, other.Literal, StringComparison.Ordinal))
				return new(2, Rule, Literal, Ends || other.Ends, padding, still, IgnoreCase || other.IgnoreCase);

			if (Rule is null && Literal is null)      return new(2, other.Rule, other.Literal, true, padding, still, other.IgnoreCase);
			if (other.Rule is null && other.Literal is null) return new(2, Rule, Literal, true, padding, still, IgnoreCase);

			return Unknown;
		}

		/// <summary>This lead, with a way in that may first read padding of these characters.</summary>
		/// <remarks>
		/// Unknown stays unknown. So does nothing: padding and then no way in at all is a
		/// continuation that may stop anywhere in the padding, which nothing here reasons about.
		/// </remarks>
		public Lead Padded(FirstSets.First padding)
		{
			return IsUnknown || IsNothing || !padding.IsKnown || padding.Ends
				? Unknown
				: new(2, Rule, Literal, Ends, Pad(Padding, Encode(padding.Ranges)), Still, IgnoreCase);
		}

		/// <summary>This lead, behind something that consumes nothing but can refuse.</summary>
		public Lead Stilled()
		{
			return IsUnknown || IsNothing ? this : new(2, Rule, Literal, Ends, Padding, true, IgnoreCase);
		}

		/// <summary>The padding as a set of characters; nothing where there is none.</summary>
		public FirstSets.First PaddingSet => Padding is null ? FirstSets.First.None : FirstSets.First.Chars(Decode(Padding));

		static string? Pad(string? one, string? other)
		{
			if (one is null)   return other;
			if (other is null || string.Equals(one, other, StringComparison.Ordinal)) return one;

			return Encode(FirstSets.First.Normalized([.. Decode(one), .. Decode(other)]));
		}

		static string Encode(IReadOnlyList<CharRange> ranges)
		{
			var text = new char[ranges.Count * 2];

			for (var i = 0; i < ranges.Count; i++)
			{
				text[i * 2]     = ranges[i].From;
				text[i * 2 + 1] = ranges[i].To;
			}

			return new string(text);
		}

		static IEnumerable<CharRange> Decode(string padding)
		{
			for (var i = 0; i + 1 < padding.Length; i += 2)
				yield return new CharRange(padding[i], padding[i + 1]);
		}

		/// <summary>
		/// Whether this already holds everything that one does — the lattice's <c>≥</c>, and
		/// not equality: the fixed point stops going round when every contribution is covered,
		/// so a test that answered "no" to two values whose join is the first of them would
		/// send the walk round for ever.
		/// </summary>
		public bool Covers(Lead other)
		{
			return IsUnknown || other.IsNothing ||
			!IsNothing &&
			(ReferenceEquals(Rule, other.Rule) && string.Equals(Literal, other.Literal, StringComparison.Ordinal) ||
				other.Rule is null && other.Literal is null) &&
			(Ends || !other.Ends) &&
			(Still || !other.Still) &&
			(IgnoreCase || !other.IgnoreCase) &&
			(other.Padding is null || Padding is not null && PaddingSet.Covers(other.PaddingSet));
		}

		/// <summary>
		/// Whether every way into this continuation is the node a look refused, or the end of
		/// the input. The end is admitted because the question is asked at the start of a turn
		/// that consumed: there are characters left there, so the end is not one of them.
		/// </summary>
		public bool Refuses(Node refused)
		{
			return !IsUnknown && !IsNothing && Padding is null && refused switch
			{
				Node.Call(var called, { Count: 0 }) => ReferenceEquals(Rule, called),
				// A look for 's' refuses a way in that reads 's', not one that reads 's'i.
				Node.Literal(var text) refusedText => Literal is not null &&
													   string.Equals(Literal, text, StringComparison.Ordinal) &&
													   (refusedText.IgnoreCase || !IgnoreCase),
				_ => false,
			};
		}
	}

	/// <summary>The rule a namespace applies at its seams, for the rule being walked.</summary>
	public static RuleSymbol? SeamOf(RuleSymbol rule, RecognitionGraph graph)
	{
		return graph is not null && graph.Trivia.TryGetValue(rule, out var trivia) &&
		trivia is Node.Call(var seam, _)
			? seam
			: null;
	}

	/// <summary>What may follow each rule, as far as the grammar settles it.</summary>
	public static IReadOnlyDictionary<RuleSymbol, Continuation> Of(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		return graph.FollowByRule ??= Settle(graph);
	}

	/// <summary>
	/// The rules marked <c>?</c> an atomic group reaches: called inside the braces, directly or
	/// through any rule, in any rule's body. Over kinds their follow is unknown
	/// (<see cref="RecognitionGraph.UnsureFollows"/>).
	/// </summary>
	static HashSet<RuleSymbol> GivingBackInsideGroups(RecognitionGraph graph)
	{
		var unsure  = new HashSet<RuleSymbol>();
		var visited = new HashSet<RuleSymbol>();

		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Atomic(var kept))
					Reach(kept);

		return unsure;

		void Reach(Node contents)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Reach(contents);

					return true;
				});

				return;
			}

			foreach (var node in NodeWalk.Descendants(contents))
			{
				if (node is not Node.Call(var called, _) || !visited.Add(called))
					continue;

				if (called.GivesBack)
					unsure.Add(called);

				if (graph.Bodies.TryGetValue(called, out var calledBody))
					Reach(calledBody);
			}
		}
	}

	/// <summary>The fixed point: what may follow each rule, grown from the publications until no call site adds to it.</summary>
	/// <remarks>
	/// <para>
	/// It ends because every change is a step up. A rule's follow is replaced only by its join with
	/// a contribution it does not cover, and the join covers both (<see cref="Continuation.Covers"/>),
	/// so the new follow is strictly above the old one. What it can be is finite: sets of characters
	/// cut from the classes and literals the grammar writes, with the end and the stop beside them;
	/// a lead, which is nothing, one node, or unknown, with its padding and three flags; what it
	/// begins with behind each such set of characters; and all of that once more as the view. Over
	/// <c>A</c> pieces of the character space that is a height of the order of <c>A²</c> for each
	/// rule, so the walk takes at most that many bodies a rule, on top of the one walk each rule
	/// begins with (<see cref="RecognitionGraph.FollowWalks"/>).
	/// </para>
	/// </remarks>
	static IReadOnlyDictionary<RuleSymbol, Continuation> Settle(RecognitionGraph graph)
	{
		var follow = new Dictionary<RuleSymbol, Continuation>();

		foreach (var rule in graph.Rules)
			follow[rule] = Continuation.None;

		// Over kinds, a rule marked `?` that an atomic group reaches gives back inside itself
		// against the group's stop, however the group's contents compose around its call: its
		// follow is unknown, and stays so (RecognitionGraph.UnsureFollows).
		var unsure = graph.OverKinds ? GivingBackInsideGroups(graph) : [];

		graph.UnsureFollows = unsure;

		foreach (var rule in unsure)
			follow[rule] = Continuation.All;

		// A publication is entered through the shape the entry method is written in — the
		// namespace's trivia, the rule, the trivia again — and that leading application is
		// a call site like any other. Left out of the walk, the trivia is never told that a
		// look may stand right behind it and want to read what the trivia would otherwise
		// swallow.
		var entries = new List<(Node Body, Continuation After, RuleSymbol? Seam)>();

		foreach (var publication in graph.Publications)
		{
			if (!follow.ContainsKey(publication.Rule))
				continue;

			// A `yield` reads each element from where the last one ended and demands nothing
			// after it: the next element is read afresh, the input may end, or the caller may
			// stop enumerating. So after the element anything may stand — what follows it can
			// begin with anything, and a skip it might take is not refused for want of a
			// continuation — and nothing after it can fail and ask it back for a shorter
			// reading, which is the stop the view says (Continuation.View). Not `None`, which
			// says that nothing can begin after the element: an optional at its end then kept
			// no way back to its skip, and `'a' & ('b' & 'c')?` refused the `a` of "aba".
			var yielded = Continuation.Sealed;

			var after = publication.Kind switch
			{
				PublishKind.Parse => Continuation.End,
				PublishKind.Yield => yielded,
				_                 => Continuation.All,
			};

			// A `parse` is also read from a position (§6.3): the same rule, entered where the
			// caller says and demanding no end, so after it anything may stand and nothing is
			// read. Said as a second entry, the trivia before the rule and not after it, for
			// the same reason the whole one is: what the end of input proves about a reading
			// does not hold for that one. A decision taken on the strength of the end — a
			// choice not kept because what it skips could not have reached it — refuses there
			// a reading the rule has. Only where the graph was asked to say so: it gives up,
			// for every parse, the proofs the whole forms rest on, and with them the
			// immediate carrier of several grammars.
			var positional = graph.PositionalFollow && publication.Kind == PublishKind.Parse;

			// Split, the positional entry is still anything to everything that reads the follow,
			// and a stop to the proofs that ask only whether what follows can fail
			// (Continuation.View): from a position nothing after the rule can.
			var stopped = graph.PositionalSplit
				? Continuation.All with { View = new Split(Continuation.Stop) }
				: Continuation.All;

			if (graph.Trivia.TryGetValue(publication.Rule, out var around))
			{
				// A yield's step is entered as a positional reading is, the trivia before the
				// element and not after it.
				entries.Add((
					publication.Kind == PublishKind.Yield
						? new Node.Sequence([around, new Node.Call(publication.Rule, [])])
						: new Node.Sequence([around, new Node.Call(publication.Rule, []), around]),
					after,
					SeamOf(publication.Rule, graph)));

				if (positional)
					entries.Add((
						new Node.Sequence([around, new Node.Call(publication.Rule, [])]),
						stopped,
						SeamOf(publication.Rule, graph)));
			}
			else
			{
				follow[publication.Rule] = follow[publication.Rule].Or(after);

				if (positional)
					follow[publication.Rule] = follow[publication.Rule].Or(stopped);
			}
		}

		// Every body contributes once, even with an empty FOLLOW: its internal call
		// sites can have constant continuations. Later only changed rules need a walk.
		var queue = new Queue<RuleSymbol>(graph.Rules);
		var queued = new HashSet<RuleSymbol>(graph.Rules);

		// Whether an atomic group in the body being walked tells its contents that nothing
		// after the group can fail (Continuation.Committed): over characters always; over
		// kinds only in a rule marked `?`, the one place something gives a turn back there.
		// Elsewhere over kinds that is so of everything already, and the contents are told
		// what they were (Machine.Commits asks the same of the group it compiles). A rule
		// marked `?` the group calls is `unsure` above, whatever it is told here.
		var commits = !graph.OverKinds;

		foreach (var (body, after, seam) in entries)
			Contribute(body, after, seam);

		var cancellation = Ambient.Current.Cancellation;

		while (queue.Count > 0)
		{
			cancellation.ThrowIfCancellationRequested();

			var rule = queue.Dequeue();

			queued.Remove(rule);
			commits = !graph.OverKinds || rule.GivesBack;
			graph.FollowWalks++;

			if (graph.Bodies.TryGetValue(rule, out var body))
				Contribute(body, follow[rule], SeamOf(rule, graph));
		}

		void Contribute(Node node, Continuation after, RuleSymbol? seam)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(
					static state =>
					{
						state.Contribute(state.Node, state.After, state.Seam);

						return true;
					},
					(Contribute: (Action<Node, Continuation, RuleSymbol?>)Contribute, Node: node, After: after, Seam: seam));

				return;
			}

			switch (node)
			{
				case Node.Call(var called, _):
				{
					// A rule lowered under another namespace peels a different seam, so
					// what this site knows past its own is no use to it. The plain half
					// travels regardless.
					var told = ReferenceEquals(SeamOf(called, graph), seam)
						? after
						: after.Unseamed();

					if (!follow.TryGetValue(called, out var held) || held.Covers(told))
						return;

					follow[called] = held.Or(told);
					if (queued.Add(called))
						queue.Enqueue(called);

					return;
				}

				// Each part is followed by the rest of the sequence, and by what follows
				// the sequence where the rest can match nothing.
				case Node.Sequence(var parts):
				{
					var next = after;

					for (var i = parts.Count - 1; i >= 0; i--)
					{
						Contribute(parts[i], next, seam);

						next = Precedes(parts[i], next, graph, seam);
					}

					return;
				}

				// Every alternative is followed by whatever the choice is.
				case Node.Choice(var alternatives):
				{
					foreach (var alternative in alternatives)
						Contribute(alternative, after, seam);

					return;
				}

				// A turn is followed by another turn or by whatever the repetition is
				// followed by — except that an optional has no other turn, and telling
				// it that one might follow poisons everything upstream of its own first
				// set. `(Argument & …)?` inside a call was telling `Argument` that
				// anything could follow it, and that "anything" walked back through
				// every rule a value can name.
				case Node.Repeat(var body, _, var max):
					Contribute(
						body,
						max == 1 ? after : Precedes(body, after, graph, seam).Or(after),
						seam);

					return;

				// A count by a length is a repetition whose bounds are known only while reading,
				// so another turn may always follow a turn unless no turn but one is allowed.
				case Node.Counted(var body, _, var max):
					Contribute(
						body,
						max is CountBound.Items(1) ? after : Precedes(body, after, graph, seam).Or(after),
						seam);

					return;

				case Node.Capture(_, var captured): Contribute(captured, after, seam); return;
				case Node.Construct(var built, _):  Contribute(built,    after, seam); return;
				case Node.Atomic(var kept):         Contribute(kept,     commits ? after.Committed() : after, seam); return;
				case Node.Marked(var kept, _):      Contribute(kept,     after, seam); return;
				case Node.Bind(_, var bound, _):    Contribute(bound,    after, seam); return;

				// The body is followed by what follows the block; the opener, read whole as braces are, by the
				// body. An opener read again at every line step as a prefix, and the role pattern, read only
				// there, are followed by text this pass cannot see: what follows them is not known.
				case Node.Block block:
				{
					Contribute(block.Body, commits && GrammarNormalizer.CommitsBody(block) ? after.Committed() : after, seam);

					var opened = Precedes(block.Body, after, graph, seam);

					Contribute(
						block.Opener,
						block.Role == BlockRole.Prefix ? Continuation.All : commits ? opened.Committed() : opened,
						seam);

					if (block.RolePattern is { } pattern)
						Contribute(pattern, Continuation.All, seam);

					return;
				}

				// Inside, the body is sealed: a look is decided at its first match and gives
				// back everything it read, so nothing after it can ever ask its body for a
				// different reading. What is read again by whatever comes next follows the
				// *look*, not its body, and that is the caller's continuation rather than
				// anything contributed here. What follows a part inside the body is unaffected:
				// the sequence above threads it, so `?(A* & B)` still hands B's first set to the
				// star — and `?(A* & ?!B)` hands it what the refusal lets through, which is why
				// the end is a stop and not nothing (Continuation.Sealed).
				case Node.Lookahead(_, var seen):
					Contribute(seen, Continuation.Sealed, seam);

					return;
			}
		}
		return follow;
	}

	/// <summary>
	/// What must begin the input where a node begins, given what must begin it where the
	/// node ends — both halves at once.
	/// </summary>
	/// <remarks>
	/// The same walk the compiler makes over a sequence, and it has to be the same: what a
	/// rule is told about its callers has to agree with what the compiler works out inside
	/// them, or a repetition would be held to something nobody meant.
	/// </remarks>
	public static Continuation Precedes(
		Node node, Continuation after, RecognitionGraph graph, RuleSymbol? seam)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(
				static state => Precedes(state.Node, state.After, state.Graph, state.Seam),
				(Node: node, After: after, Graph: graph, Seam: seam));

		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		// A view is composed as the halves are, on its own: the halves never see the stop it holds. So is
		// a kept end.
		if (after.View is not null || after.KeptEnd is not null)
		{
			var surface = Precedes(node, after.Surface, graph, seam);

			if (after.View is { } view)
				surface = surface with { View = new Split(Precedes(node, view.Value, graph, seam)) };

			if (after.KeptEnd is { } kept)
				surface = surface with { KeptEnd = new Split(Precedes(node, kept.Value, graph, seam)) };

			return surface;
		}

		var cache = graph.Continuations;
		if (cache is null)
			return ComputePrecedes(node, after, graph, seam);

		var key = cache.Of(node, after, seam);
		if (!cache.Precedes.TryGetValue(key, out var result))
			cache.Precedes[key] = result = ComputePrecedes(node, after, graph, seam);
		return result;
	}

	/// <summary>
	/// What a continuation that begins with <paramref name="node"/> and goes on as
	/// <paramref name="after"/> says begins to <em>consume</em>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Two rules hold this to what it can actually prove, and they are the proof itself.
	/// <b>A node that may read nothing answers unknown</b> rather than handing the question
	/// on to what follows it: where the continuation can match empty, what decides a
	/// give-back is whatever stands behind it and in the end the end of the input, and
	/// chasing that is reasoning nobody here has written down. <b>Only a call and a literal
	/// are keys</b>, because those are what a negative look is written over; an element is
	/// a fresh node at every mention, so identity would call two spellings of one class
	/// different and prove nothing.
	/// </para>
	/// <para>
	/// The other half of the proof lives where the answer is used
	/// (<see cref="Determinism.NeverGivesBack"/>): the turn must consume, so that the start
	/// of a completed turn has input left and the end of the text is not one of the ways in.
	/// </para>
	/// </remarks>
	static Lead LeadOf(Node node, Continuation after, RecognitionGraph graph)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(
				static state => LeadOf(state.Node, state.After, state.Graph), (Node: node, After: after, Graph: graph));

		if (AtEnd(node, graph))
			return Lead.Ending;

		// A positional stop behind something that can refuse is a way in that may begin anywhere
		// (FirstSets.Past): no node is every way in there.
		var stops = after.Plain.Stops || after.AfterSeam.Stops;

		switch (node)
		{
			// A call of a rule that must read something is the way in, and the rule is the key.
			case Node.Call(var called, { Count: 0 }):
				return FirstSets.Nullable(node, graph) ? Lead.Unknown : Lead.Calling(called);

			case Node.Literal(var text):
				return text.Length == 0 ? after.Lead : Lead.Reading(text, ((Node.Literal)node).IgnoreCase);

			// Zero-width: it decides nothing about what is consumed, so the question passes
			// through to whatever consumes next — marked as standing behind something that can
			// refuse where it is not merely empty.
			case Node.Empty:
				return after.Lead;

			case Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading:
				return stops ? Lead.Unknown : after.Lead.Stilled();

			case Node.Choice { Selection: not null } when stops:
				return Lead.Unknown;

			case Node.Capture(_, var captured):  return LeadOf(captured, after, graph);
			case Node.Construct(var built, _):   return LeadOf(built,    after, graph);
			case Node.Atomic(var kept):          return LeadOf(kept,     after, graph);
			case Node.Marked(var kept, _):       return LeadOf(kept,     after, graph);
			case Node.Bind(_, var bound, _):     return LeadOf(bound,    after, graph);

			// A count that must take a turn leads as its turn does; one that may take none,
			// because a length may be zero, is the unknown a run that may be empty is.
			case Node.Counted(var body, CountBound.Items(> 0), _):
				return LeadOf(body, after, graph);

			// Optional padding is followed: what the way in begins to consume with is what
			// follows it, read after any of it (Lead.Padding).
			case Node.Repeat(var body, var min, _):
				if (min == 0 && PaddingOf(body, graph) is { } pads)
					return after.Lead.Padded(pads);

				return min == 0 ? Lead.Unknown : LeadOf(body, after, graph);

			case Node.Choice(var alternatives):
			{
				var merged = Lead.Nothing;

				foreach (var alternative in alternatives)
					merged = merged.Or(LeadOf(alternative, after, graph));

				return merged;
			}

			case Node.Sequence(var parts):
			{
				// What optional padding the parts read first, and whether something that can
				// refuse stood among them: carried to the lead of the part that consumes.
				FirstSets.First? padding = null;
				var still = false;

				Lead Carried(Lead lead)
				{
					lead = still ? lead.Stilled() : lead;

					return padding is null ? lead : lead.Padded(padding);
				}

				foreach (var part in parts)
				{
					if (padding is not null && AtEnd(part, graph))
						return Carried(Lead.Ending);

					if (FirstSets.Nullable(part, graph))
					{
						// Zero-width parts are stepped over; a part that may read nothing but
						// could have read something is the unknown this refuses to guess at,
						// unless it is padding.
						if (part is Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading)
						{
							still |= part is not Node.Empty;

							continue;
						}

						if (part is Node.Repeat(var body, 0, _) && PaddingOf(body, graph) is { } more)
						{
							padding = padding is null ? more : padding.Or(more);

							continue;
						}

						return Lead.Unknown;
					}

					return Carried(LeadOf(part, after, graph));
				}

				return still && stops ? Lead.Unknown : Carried(after.Lead);
			}

			default:
				return Lead.Unknown;
		}
	}

	/// <summary>
	/// The characters a repetition's body is, where it is one character class and nothing else —
	/// written in place, or named by a rule that is only that — and null where it is anything more.
	/// </summary>
	internal static FirstSets.First? PaddingOf(Node body, RecognitionGraph graph)
	{
		var seen = new HashSet<RuleSymbol>();

		while (body is Node.Call(var rule, { Count: 0 }) && seen.Add(rule) && graph.Bodies.TryGetValue(rule, out var named))
			body = named;

		if (body is not (Node.Element or Node.Literal { Text.Length: 1, IgnoreCase: false }))
			return null;

		var first = FirstSets.Of(body, graph);

		return first.IsKnown && !first.Ends ? first : null;
	}

	static Continuation ComputePrecedes(
		Node node, Continuation after, RecognitionGraph graph, RuleSymbol? seam)
	{
		var made = Characters(node, after, graph, seam);

		return Behind(node, made, after, graph, seam) with { Lead = LeadOf(node, after, graph) };
	}

	/// <summary>
	/// What <paramref name="made"/>, the continuation before <paramref name="node"/>, begins with
	/// where a word character stands before it (<see cref="Continuation.BeginsBehind"/>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// A look behind a word literal begins with refuses every way through it where one of its
	/// characters stands before: what such a way begins with is left out, for those characters. A
	/// node that may read nothing leaves the question to what follows it as well as to itself, as the
	/// plain half does; one that must read something begins with its own first set whatever stands
	/// before it. A sequence, a choice and what only wraps a node are composed by the walk that made
	/// them, and a repetition is its turn or, where it may take none, what follows it.
	/// </para>
	/// <para>
	/// A look ahead reads what it looks at without consuming it, and the plain half counts that, so
	/// that a run is not settled before a look that wants a character the run took; nothing is
	/// narrowed past one, nor past a count, whose turns are known only while reading. Over kinds a
	/// keyword's look behind is the lexer's question and not a character's (§4.6), so nothing is
	/// narrowed there at all.
	/// </para>
	/// </remarks>
	static Continuation Behind(Node node, Continuation made, Continuation after, RecognitionGraph graph, RuleSymbol? seam)
	{
		if (graph.OverKinds || AtEnd(node, graph))
			return made with { BeginsBehind = null, Behind = null };

		switch (node)
		{
			case Node.Sequence or Node.Choice or Node.Capture or Node.Construct or Node.Atomic or Node.Marked or Node.Bind
				or Node.Block:
				return made;

			case Node.Behind(var test) when test.References.Count == 0:
				return made.NarrowedBehind(FirstSets.First.None, FirstSets.OfElement(test));

			case Node.Repeat(var body, var min, _):
			{
				var turn = Precedes(body, new Continuation(made.Plain, FirstSets.First.All), graph, seam);

				// Where neither the turn nor, past a run that may take none, what follows it narrows
				// anything, every character is left the plain half: what NarrowedBehind would say of
				// the sets below, without working them out.
				if (turn.Behind is null && (min > 0 || after.Behind is null))
					return made with { BeginsBehind = null, Behind = null };

				return min == 0
					? made.NarrowedBehind(
						turn.BeginsAfterRefused.Or(after.BeginsAfterRefused), turn.RefusedBehind.And(after.RefusedBehind))
					: made.NarrowedBehind(turn.BeginsAfterRefused, turn.RefusedBehind);
			}

			case Node.Lookahead or Node.Counted:
				return made with { BeginsBehind = null, Behind = null };

			default:
				// What follows narrows nothing, so neither does a node that may read nothing before it:
				// asked first, since the first set below is worked out afresh for every node it is asked of.
				return after.Behind is not null && FirstSets.Nullable(node, graph)
					? made.NarrowedBehind(FirstSets.Precedes(node, after.BeginsAfterRefused, graph), after.RefusedBehind)
					: made with { BeginsBehind = null, Behind = null };
		}
	}

	/// <summary>The two character halves, which is what this answered before there was a third.</summary>
	static Continuation Characters(
		Node node, Continuation after, RecognitionGraph graph, RuleSymbol? seam)
	{
		switch (node)
		{
			// The end: it reads nothing, and nothing after it can be read.
			case var end when AtEnd(end, graph):
				return Continuation.End;

			// The seam itself, standing first: what follows once it has been read is the
			// old continuation as it plainly was. That is the definition of the other half.
			case Node.Call(var called, _) when seam is not null && ReferenceEquals(called, seam):
				return new Continuation(Plainly(node, after.Plain, graph), FirstSets.Past(node, after.Plain, graph));

			// A rule of the same namespace that begins by reading the seam: past it, what the
			// rest of the rule begins with. A publication's rule is entered after the seam and
			// almost always opens with a repetition spaced by it.
			case Node.Call(var called, { Count: 0 }) when seam is not null &&
				ReferenceEquals(SeamOf(called, graph), seam) &&
				graph.Bodies.TryGetValue(called, out var calledBody) &&
				Unwrapped(calledBody) is Node.Sequence(var calledParts) && calledParts.Count > 1 &&
				calledParts[0] is Node.Call(var leading, _) && ReferenceEquals(leading, seam):
				return new Continuation(
					Plainly(node, after.Plain, graph),
					Plainly(new Node.Sequence([.. calledParts.Skip(1)]), after.Plain, graph));

			// Structure is walked rather than summarized, or a sequence that merely leads
			// with the seam would be taxed for beginning with trivia characters — which is
			// precisely the shape every spaced continuation has.
			case Node.Sequence(var parts):
			{
				var next = after;

				for (var i = parts.Count - 1; i >= 0; i--)
					next = Precedes(parts[i], next, graph, seam);

				return next;
			}

			// Its opener, then its body.
			case Node.Block block:
				return Precedes(block.Opener, Precedes(block.Body, after, graph, seam), graph, seam);

			case Node.Choice(var alternatives) choice:
			{
				var merged = Continuation.None;

				foreach (var alternative in alternatives)
					merged = merged.Or(Precedes(alternative, after, graph, seam));

				// A selector picks one case and does not try the others: where the case it picks
				// refuses, the choice fails, though another case would have read nothing and
				// stopped. So a positional stop carried through one of its cases is anything
				// (FirstSets.Past), as it is past every other node that can refuse reading nothing.
				if (choice.Selection is not null)
					merged = merged with
					{
						Plain     = merged.Plain.Stops ? FirstSets.First.All : merged.Plain,
						AfterSeam = merged.AfterSeam.Stops ? FirstSets.First.All : merged.AfterSeam,
					};

				return merged;
			}

			// A look consumes nothing but it still reads, so what stands before it is
			// followed by what the look reads as well as by what follows the look. A
			// refusal reads too: it has to see the characters it refuses before it can say
			// they are not there, and where they are not there the rest reads them
			// instead. Either way the answer is the same union, and leaving it out is what
			// let a run before a look be called settled when the look was about to want a
			// character the run had taken.
			case Node.Lookahead(var positive, var watched):
			{
				var read  = FirstSets.Of(watched, graph);

				// Past a refusal of one character, a positional stop is where that character is not
				// (FirstSets.Past), and a give-back that wants what follows to succeed on a character
				// the refusal refused wants nothing: its own characters are not added there.
				var plain = !positive && after.Plain.Stops && FirstSets.Refused(node, graph) is not null
					? Plainly(node, after.Plain, graph)
					: read.Or(Plainly(node, after.Plain, graph));

				var seamFirst = seam is not null && graph.Bodies.TryGetValue(seam, out var body)
					? FirstSets.Of(body, graph)
					: FirstSets.First.None;

				var past = read.Overlaps(seamFirst) ? FirstSets.First.All : read;

				return new Continuation(plain, past.Or(FirstSets.Past(node, after.AfterSeam, graph)));
			}

			case Node.Capture(_, var captured):  return Precedes(captured, after, graph, seam);
			case Node.Construct(var built, _):   return Precedes(built,    after, graph, seam);
			case Node.Atomic(var kept):          return Precedes(kept,     after, graph, seam);
			case Node.Marked(var kept, _):       return Precedes(kept,     after, graph, seam);
			case Node.Bind(_, var bound, _):     return Precedes(bound,    after, graph, seam);

			// As a repetition, taken as one that may take no turn unless a number says it must
			// take one: a length may be zero.
			case Node.Counted(var body, var min, _):
			{
				var plain = Plainly(node, after.Plain, graph);
				var turn = Precedes(
					body,
					new Continuation(plain, FirstSets.First.All),
					graph, seam);

				return new Continuation(
					plain,
					min is CountBound.Items(> 0) ? turn.AfterSeam : turn.AfterSeam.Or(after.AfterSeam));
			}

			// A turn is either taken — and then it stands before another turn or before the
			// continuation, with anything past its own seam unknowable from here — or, for
			// a run that may be empty, not taken at all.
			case Node.Repeat(var body, var min, _):
			{
				var plain = Plainly(node, after.Plain, graph);
				var turn = Precedes(
					body,
					new Continuation(plain, FirstSets.First.All),
					graph, seam);

				return new Continuation(
					plain,
					min == 0 ? turn.AfterSeam.Or(after.AfterSeam) : turn.AfterSeam);
			}

			default:
			{
				var plain = Plainly(node, after.Plain, graph);
				var first = FirstSets.Of(node, graph);

				if (first.Nothing)
					return after with { Plain = plain, AfterSeam = FirstSets.Past(node, after.AfterSeam, graph) };

				// A leaf that does not lead with the seam. A turn's seam may still have
				// consumed input where this continuation would have to begin, so its first
				// set counts past the seam only where the seam could not even have begun
				// there — and whether the seam could have *carried on* over it is
				// <c>Contained</c>'s question, asked where the peel is used, not here.
				var seamFirst = seam is not null && graph.Bodies.TryGetValue(seam, out var seamBody)
					? FirstSets.Of(seamBody, graph)
					: FirstSets.First.None;

				var past = first.Overlaps(seamFirst) ? FirstSets.First.All : first;

				return new Continuation(
					plain,
					FirstSets.Nullable(node, graph) ? past.Or(FirstSets.Past(node, after.AfterSeam, graph)) : past);
			}
		}
	}

	/// <summary>The plain half alone, as it always was.</summary>
	public static FirstSets.First Plainly(Node node, FirstSets.First after, RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (AtEnd(node, graph))
			return FirstSets.First.End;

		// Part by part, so that an end inside it stops what follows from being let through.
		if (node is Node.Sequence(var parts))
		{
			for (var i = parts.Count - 1; i >= 0; i--)
				after = Plainly(parts[i], after, graph);

			return after;
		}

		return FirstSets.Precedes(node, after, graph);
	}

	/// <summary>A rule's body as it reads, past what builds and names it.</summary>
	static Node Unwrapped(Node body)
	{
		return body switch
		{
			Node.Construct(var built, _) => Unwrapped(built),
			Node.Capture(_, var captured) => Unwrapped(captured),
			Node.Bind(_, var bound, _) => Unwrapped(bound),
			_ => body,
		};
	}

	/// <summary>
	/// Whether a node matches only at the end of the input: <c>?!any</c>, or a rule that is
	/// nothing else — <c>eof</c>.
	/// </summary>
	/// <remarks>
	/// It reads nothing, so it is nullable and what follows it would ordinarily be let through as
	/// what may begin the input where it stands. Where it succeeds nothing follows, so the end is
	/// the whole answer.
	/// </remarks>
	internal static bool AtEnd(Node node, RecognitionGraph graph)
	{
		return node switch
		{
			Node.Lookahead(false, Node.Element { IsNegated: true, Ranges.Count: 0, Categories.Count: 0, References.Count: 0 }) => true,
			Node.Call(var called, { Count: 0 }) => graph.Bodies.TryGetValue(called, out var body) &&
				body is Node.Lookahead(false, Node.Element { IsNegated: true, Ranges.Count: 0, Categories.Count: 0, References.Count: 0 }),
			_ => false,
		};
	}
}
