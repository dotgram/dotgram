using System;
using System.Runtime.CompilerServices;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>Contextual answers owned by one graph whose FIRST estimates have settled.</summary>
sealed class ContinuationCache
{
	/// <remarks>
	/// <para>
	/// The lead belongs in the key as much as the two character halves do: two continuations
	/// that begin with the same characters and different nodes are different questions, and
	/// answering the second from the first is how a repetition would be told it never gives
	/// back on the strength of somebody else's continuation.
	/// </para>
	/// <para>
	/// So does what the continuation begins with behind a word (<see cref="FollowSets.Continuation.BeginsBehind"/>):
	/// two continuations alike in every other half and not in that one are two answers to whether a
	/// run gives back, and to what stands before a node. Minus one where nothing is narrowed.
	/// </para>
	/// <para>
	/// And what it begins with past a seam read right before it (<see cref="FollowSets.Continuation.Joined"/>): what a
	/// seam before it is followed by. Minus one where that is the plain half.
	/// </para>
	/// </remarks>
	internal readonly record struct Key(
		Node Node, RuleSymbol? Seam, int Plain, int AfterSeam, FollowSets.Lead Lead, int BeginsBehind, int Behind, int Joined);

	sealed class Keys : IEqualityComparer<Key>
	{
		public bool Equals(Key x, Key y)
		{
			return ReferenceEquals(x.Node, y.Node) &&
			ReferenceEquals(x.Seam, y.Seam) && x.Plain == y.Plain && x.AfterSeam == y.AfterSeam &&
			x.Lead.Equals(y.Lead) && x.BeginsBehind == y.BeginsBehind && x.Behind == y.Behind && x.Joined == y.Joined;
		}

		public int GetHashCode(Key key)
		{
			unchecked
			{
				var hash = RuntimeHelpers.GetHashCode(key.Node);
				hash = hash * 31 + (key.Seam is null ? 0 : RuntimeHelpers.GetHashCode(key.Seam));
				hash = (hash * 31 + key.Plain) * 31 + key.AfterSeam;
				hash = ((hash * 31 + key.BeginsBehind) * 31 + key.Behind) * 31 + key.Joined;
				return hash * 31 + key.Lead.GetHashCode();
			}
		}
	}

	sealed class FirstIdentity : IEqualityComparer<FirstSets.First>
	{
		public bool Equals(FirstSets.First? x, FirstSets.First? y)
		{
			return ReferenceEquals(x, y);
		}

		public int GetHashCode(FirstSets.First value)
		{
			return RuntimeHelpers.GetHashCode(value);
		}
	}

	sealed class FirstContents : IEqualityComparer<FirstSets.First>
	{
		public bool Equals(FirstSets.First? x, FirstSets.First? y)
		{
			return ReferenceEquals(x, y) ||
			x is not null && y is not null && FirstSets.Same(x, y);
		}

		public int GetHashCode(FirstSets.First value)
		{
			unchecked
			{
				var hash = (value.Anything ? 1 : 0) | (value.Nothing ? 2 : 0) | (value.Ends ? 4 : 0) | (value.Stops ? 8 : 0);
				foreach (var range in value.Ranges)
					hash = (hash * 31 + range.From) * 31 + range.To;
				return hash;
			}
		}
	}

	readonly Dictionary<FirstSets.First, int> _identities = new(new FirstIdentity());
	readonly Dictionary<FirstSets.First, int> _contents = new(new FirstContents());
	internal readonly Dictionary<Key, FollowSets.Continuation> Precedes = new(new Keys());
	internal readonly Dictionary<Key, bool> Possessive = new(new Keys());
	internal readonly Dictionary<Key, bool> NeverGivesBack = new(new Keys());

	/// <summary>
	/// Whether the body of a rule outside every cycle has one match under a continuation, keyed by
	/// that body (<c>Determinism.Of</c>). Only such a rule: what is assumed of a rule met again on
	/// the way down cannot touch one that reaches no rule above it, so its answer is the same on
	/// every path to it.
	/// </summary>
	internal readonly Dictionary<Key, bool> Determinate = new(new Keys());

	int Identify(FirstSets.First first)
	{
		if (_identities.TryGetValue(first, out var id))
			return id;
		if (!_contents.TryGetValue(first, out id))
			_contents.Add(first, id = _contents.Count);
		_identities.Add(first, id);
		return id;
	}

	internal Key Of(Node node, FollowSets.Continuation following, RuleSymbol? seam)
	{
		return new(
			node, seam, Identify(following.Plain), Identify(following.AfterSeam), following.Lead,
			following.BeginsBehind is { } begins ? Identify(begins) : -1,
			following.Behind is { } behind ? Identify(behind) : -1,
			following.Joined is { } joined ? Identify(joined) : -1);
	}
}
