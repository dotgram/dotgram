using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace DotGram.Sql;

// Where a node was written: shared by the tree every SQL parser builds, in Ast/SqlAst.cs, whose
// ISqlNode extends ISqlSpan, and by the records the T-SQL rules read before they build it.

/// <summary>
/// Where a node was written, in characters of the input the parser was given.
/// </summary>
/// <remarks>
/// <para>
/// The node's own text and not the trivia around it, so that a comment falls between two
/// spans rather than inside one — which is what lets a second pass hand every comment to
/// the innermost node it stands in.
/// </para>
/// <para>
/// A located T-SQL reading also says where the text in front of the node begins
/// (<see cref="GapStart"/>): the end of the token before the node's first, or where the reading
/// began. What lies between it and <see cref="At"/> is trivia — spacing and comments — and
/// nothing else, so a comment in front of a node is found without reading anything but that
/// gap. Which part of it belongs to the token before (the rest of its line) and which to the
/// node is a question for whoever reads the comments, not for the reading.
/// </para>
/// </remarks>
public readonly record struct SqlSpan
{
	/// <summary>
	/// The length, or its complement where the span is stale: a node copied with <c>with</c>
	/// keeps where its original was written, and says that the copy may no longer be that text.
	/// </summary>
	readonly int _length;

	// The parameters are named as the positional record of 0.2 named them, so that a
	// call written with named arguments — `new SqlSpan(At: 1, Length: 2)` — still compiles.

	/// <summary>A span of <paramref name="Length"/> characters at <paramref name="At"/>, with nothing in front of it.</summary>
	public SqlSpan(int At, int Length)
	{
		this.At  = At;
		_length  = Length;
		GapStart = At;
	}

	/// <summary>
	/// A span of <paramref name="Length"/> characters at <paramref name="At"/>, the text in front of
	/// which begins at <paramref name="GapStart"/>.
	/// </summary>
	public SqlSpan(int At, int Length, int GapStart)
	{
		this.At       = At;
		_length       = Length;
		this.GapStart = GapStart;
	}

	SqlSpan(int at, int length, int gapStart, bool stale)
	{
		At       = at;
		_length  = stale ? ~length : length;
		GapStart = gapStart;
	}

	/// <summary>The first character.</summary>
	public int At { get; init; }

	/// <summary>How many characters.</summary>
	/// <remarks>Setting it, in an object initializer or a <c>with</c>, makes a span that is not stale.</remarks>
	public int Length
	{
		get
		{
			return _length < 0 ? ~_length : _length;
		}

		init
		{
			_length = value;
		}
	}

	/// <summary>
	/// Where the text in front of the node begins: the end of the token before it, or where the
	/// reading began. <see cref="At"/> where nothing was said, which is an empty gap.
	/// </summary>
	/// <remarks>
	/// Nought in a span made with an object initializer that does not set it, where the two-number
	/// constructor sets it to <see cref="At"/>.
	/// </remarks>
	public int GapStart { get; init; }

	/// <summary>
	/// Whether the node was copied with <c>with</c> since it was read. The span is still where its
	/// original was written, and the gap still what stood in front of it; the copy's text may differ.
	/// </summary>
	public bool IsStale => _length < 0;

	/// <summary>One past the last character, for a reader that wants the other end.</summary>
	public int End => At + Length;

	/// <summary>Whether anything was recorded, which nothing is unless a parser asked for it.</summary>
	public bool Known => Length > 0 || At > 0;

	/// <summary>The same span, said to be stale.</summary>
	internal SqlSpan Stale()
	{
		return new SqlSpan(At, Length, GapStart, stale: true);
	}

	/// <summary>The length as it is kept: its complement where the span is stale.</summary>
	internal int StoredLength => _length;

	/// <summary>
	/// A span of a length kept as <see cref="StoredLength"/> keeps it, the text in front of which
	/// begins where it does: what <see cref="SqlLocation"/> hands back.
	/// </summary>
	internal static SqlSpan Stored(int at, int storedLength)
	{
		return new SqlSpan(at, storedLength < 0 ? ~storedLength : storedLength, at, stale: storedLength < 0);
	}

	/// <summary>Where and how much, as the span was once written as a pair.</summary>
	public void Deconstruct(out int At, out int Length)
	{
		At     = this.At;
		Length = this.Length;
	}
}

/// <summary>
/// What a node of the SQL:2023 tree holds its span in: where it was written and how much, kept out
/// of the record's equality.
/// </summary>
/// <remarks>
/// <para>
/// Two trees of the same text read the same whether or not anybody asked where they were written,
/// and whatever spacing and comments stood between their parts: equality is about what was said.
/// A record compares every field it has, so the field holding the span is of a type all of whose
/// values are equal. Two equal subtrees written in different places therefore compare equal too —
/// a table keyed by node has to be keyed by reference.
/// </para>
/// <para>
/// Two numbers and not a whole <see cref="SqlSpan"/>: every node of the tree carries one, located or
/// not, and eight bytes are what a record pays where the span's twelve were padded to sixteen. A
/// span it hands back has its gap begin at <see cref="SqlSpan.At"/>, which is all a node of this
/// tree was ever offered; what lies in front of a node is the reading's to say, not the node's.
/// </para>
/// <para>
/// A value the T-SQL reader builds is told where it was written in every reading, since what builds
/// the statement around it reads the text by the span; only a reading asked for locations keeps it
/// for everybody (<see cref="Publishing"/>). A span kept for the reading alone is held with its start
/// complemented, so that <see cref="Span"/> says nothing and <see cref="Read"/> says where.
/// </para>
/// </remarks>
internal readonly struct SqlLocation : IEquatable<SqlLocation>
{
	/// <summary>The first character, or its complement where the span is the reading's alone.</summary>
	readonly int _at;

	/// <summary>The length, or its complement where the span is stale (<see cref="SqlSpan.StoredLength"/>).</summary>
	readonly int _length;

	public SqlLocation(SqlSpan span)
	{
		_at     = span.At;
		_length = span.StoredLength;
	}

	SqlLocation(int at, int length)
	{
		_at     = at;
		_length = length;
	}

	/// <summary>
	/// Whether the reading under way keeps the spans it tells the values it builds: one asked for locations. Set by the
	/// reader's entries around a reading (<see cref="SqlReading"/>).
	/// </summary>
	internal static bool Publishing
	{
		get
		{
			return SqlReading.Publishes;
		}
	}

	/// <summary>A span told by a reading: kept for everybody where the reading publishes it, and for the reading alone where not.</summary>
	public static SqlLocation Told(int at, int length)
	{
		return new SqlLocation(Publishing ? at : ~at, length);
	}

	public SqlSpan Span
	{
		get
		{
			return _at < 0 ? default : SqlSpan.Stored(_at, _length);
		}
	}

	/// <summary>Where a reading said the node was written, whether it kept the span for everybody or not.</summary>
	public SqlSpan Read
	{
		get
		{
			return SqlSpan.Stored(_at < 0 ? ~_at : _at, _length);
		}
	}

	// Equality and the hash recurse, and a deep tree — a chain of a hundred thousand `+`, which the
	// parser reads — would end the process with a stack overflow that nothing can catch. So every
	// node checks the stack before it compares or hashes what it holds, and throws
	// InsufficientExecutionStackException instead. A record of a family reaches this slot first: its
	// Equals and GetHashCode begin with the root's, and the root declares nothing before the slot. It
	// is one call, so that the root's Equals, which the compiler writes, stays small enough to be
	// inlined into every derived record's. A sealed record of no family compares its positional
	// members before the slot, so it checks in its EqualityContract instead, which its Equals and
	// GetHashCode read first (Guard).

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Equals(SqlLocation other)
	{
		RuntimeHelpers.EnsureSufficientExecutionStack();

		return true;
	}

	public override bool Equals(object? obj)
	{
		return obj is SqlLocation;
	}

	/// <summary>The stack check, for a sealed record of no family to make in its EqualityContract.</summary>
	public static Type Guard(Type contract)
	{
		RuntimeHelpers.EnsureSufficientExecutionStack();

		return contract;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public override int GetHashCode()
	{
		RuntimeHelpers.EnsureSufficientExecutionStack();

		return 0;
	}
}

/// <summary>
/// What a node of the T-SQL tree holds its span in: the whole span, the start of the gap in front of
/// the node with it, kept out of the record's equality as <see cref="SqlLocation"/> keeps its own.
/// </summary>
/// <remarks>
/// A copy made with <c>with</c> passes through the record's copy constructor, which keeps where
/// the original was written and marks it stale (<see cref="SqlSpan.IsStale"/>).
/// </remarks>
internal readonly struct SqlSyntaxLocation : IEquatable<SqlSyntaxLocation>
{
	public SqlSyntaxLocation(SqlSpan span)
	{
		Span = span;
	}

	public SqlSpan Span { get; }

	/// <summary>What a copy holds: the same place, stale.</summary>
	public SqlSyntaxLocation Copied()
	{
		return Span.Known || Span.GapStart != 0 ? new SqlSyntaxLocation(Span.Stale()) : this;
	}

	// The stack is checked here for the reason SqlLocation gives.

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Equals(SqlSyntaxLocation other)
	{
		RuntimeHelpers.EnsureSufficientExecutionStack();

		return true;
	}

	public override bool Equals(object? obj)
	{
		return obj is SqlSyntaxLocation;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public override int GetHashCode()
	{
		RuntimeHelpers.EnsureSufficientExecutionStack();

		return 0;
	}
}

/// <summary>
/// Something a record holds and its equality does not look at, the way <see cref="SqlLocation"/>
/// holds a span: where a batch was read from.
/// </summary>
internal readonly struct SqlUncompared<T> : IEquatable<SqlUncompared<T>>
	where T : class
{
	public SqlUncompared(T? value)
	{
		Value = value;
	}

	public T? Value { get; }

	public bool Equals(SqlUncompared<T> other)
	{
		return true;
	}

	public override bool Equals(object? obj)
	{
		return obj is SqlUncompared<T>;
	}

	public override int GetHashCode()
	{
		return 0;
	}
}

/// <summary>
/// What a record holds a spelling in: a property marked <c>[Spelling]</c>, which says which of the words the reference
/// gives one meaning was written. It takes part in the record's equality and hash, as every other detail does, except
/// inside <see cref="SqlComparer.Semantic"/>, which leaves it out.
/// </summary>
/// <remarks>
/// <para>
/// A property is <c>get =&gt; _x.Value; init =&gt; _x = new(value);</c> over a field of this type, so the record the
/// compiler writes compares and hashes the slot rather than the value: the slot compares its value with the type's
/// default comparer and hashes it, without boxing it, and inside <see cref="SqlComparer.Semantic"/> answers equal and
/// hashes as nothing. So <c>!=</c> and <c>&lt;&gt;</c>, <c>PROC</c> and <c>PROCEDURE</c>, are unequal trees, and equal
/// ones to that comparer.
/// </para>
/// <para>
/// Equal values are equal without asking which comparison runs, which is what two equal trees ask at every slot; only a
/// pair that differs, and the hash, read whether a semantic comparison is under way on this thread.
/// </para>
/// </remarks>
internal readonly struct SqlSpelling<T> : IEquatable<SqlSpelling<T>>
{
	public SqlSpelling(T value)
	{
		Value = value;
	}

	public T Value { get; }

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Equals(SqlSpelling<T> other)
	{
		return EqualityComparer<T>.Default.Equals(Value, other.Value) || SqlComparer.LeavesOutSpellings;
	}

	public override bool Equals(object? obj)
	{
		return obj is SqlSpelling<T> other && Equals(other);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public override int GetHashCode()
	{
		if (Value is null || SqlComparer.LeavesOutSpellings)
			return 0;

		return EqualityComparer<T>.Default.GetHashCode(Value);
	}
}

/// <summary>
/// What a T-SQL reading that was asked for locations offers a node: its span and where the text
/// in front of it begins.
/// </summary>
/// <remarks>
/// The interface the T-SQL grammar names for its located reading, internal because the reader is
/// the only caller; <see cref="ISqlSpan"/> is what everybody else sees.
/// </remarks>
internal interface ISqlLocatable : ISqlSpan
{
	/// <summary>Offer a range and the start of the gap in front of it; the last offer is kept.</summary>
	void Locate(int at, int length, int gapStart);
}

/// <summary>
/// A node that can say where it was written.
/// </summary>
/// <remarks>
/// <para>
/// <b>A method and not a setter, because the policy is not the parser's.</b> The reader offers
/// a value the range of the rule that made it, and what to do with the offer is decided here.
/// </para>
/// <para>
/// <b>A span is the range of the rule that made the value.</b> A value completed from a tail —
/// <c>Syntax.Predicated</c> copies one with <c>with</c> — is made by the rule that completed it,
/// and claims <c>b = 2</c> rather than the tail's <c>= 2</c>. A rule that only hands back a value
/// another rule made — <c>WhereClause = "WHERE"i &amp; c: SearchCondition =&gt; @(c)</c> — offers
/// nothing, in every located reading, so the condition does not claim the <c>WHERE</c> in front
/// of it: every clause's keyword stays outside the value it introduces, and a node that is its
/// brackets or its key word is made where they are read.
/// </para>
/// <para>
/// It mutates, once, on a node the reader has just made and nothing has yet seen. An
/// <c>init</c> would mean <c>with</c>, and <c>with</c> would copy every node of every tree to
/// record a number that was already known.
/// </para>
/// <para>
/// A grammar asks for this by naming the interface —
/// <c>[Gram("X.gram", LocationType = typeof(ISqlSpan))]</c> — and a grammar that does not ask
/// pays nothing: <c>Rfc3986</c> and <c>ExpressionParser</c> are recognizers and want no
/// positions, which is what <c>docs/ast.md</c> says and stays true where it was right.
/// </para>
/// <para>
/// <b>Every node keeps its public properties under trimming and Native AOT.</b> <see cref="SqlWalker"/>
/// finds what a node holds from its type's properties, and T-SQL's own rules walk what they read
/// to decide whether a statement reads: a trimmed application whose nodes had lost them would
/// walk no further than the root, and refuse statements the same parser reads elsewhere. The
/// annotation is inherited by every type that implements this one.
/// </para>
/// </remarks>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
public interface ISqlSpan
{
	/// <summary>Where this was written, once a reader has said so.</summary>
	SqlSpan Span { get; }

	/// <summary>
	/// Offer a range: the reader calls this with the range of the rule that made the value, and a
	/// rule that only hands the value back offers nothing.
	/// </summary>
	void Locate(int at, int length);
}
