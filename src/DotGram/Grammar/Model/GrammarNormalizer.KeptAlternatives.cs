using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// Inside braces, an alternative after one that cannot fail is never chosen.
/// </summary>
/// <remarks>
/// <para>
/// Braces keep the first reading of what they hold (§3.3), and a choice reads its alternatives in order. Where an
/// alternative succeeds wherever it is tried, reading nothing if it must (<c>'a'?</c>, <c>'a'*</c>, <c>()</c>, a rule
/// that is such), and nothing after the choice up to the closing brace can fail, that alternative is the reading the
/// braces keep, and every alternative after it is never tried: <c>{ 'a'? | 'b' }</c> reads nothing on <c>b</c>, and
/// <c>{ 'a'? | 'b' } &amp; eof</c> refuses it. Outside braces a later alternative is still tried when what follows
/// fails, so only braces are asked, and a lookahead, whose reading is not kept, is not.
/// </para>
/// <para>
/// Judged on the rules as declared, once they are lowered and before anything is specialized, folded or spaced, and
/// not of the standard library's rules. A call is followed only to whether the rule it calls cannot fail; a choice in
/// the rule called is that rule's own question, since the rule may be called outside braces too.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	/// <summary>An alternative inside braces after one that cannot fail.</summary>
	public const string KeptAlternative = "GRAM4069";

	/// <summary>Where each alternative of a choice was written, for <see cref="KeptAlternative"/>.</summary>
	readonly Dictionary<Node, Location> _alternativesAt = new(NodeIdentity.Instance);

	void CheckKeptAlternatives()
	{
		HashSet<RuleSymbol>? unfailing = null;

		foreach (var rule in _rules)
		{
			if (IsStandardLibrary(rule) || !_bodies.TryGetValue(rule, out var body) ||
				!NodeWalk.Descendants(body).Any(static node => node is Node.Atomic or Node.Block))
				continue;

			unfailing ??= UnfailingRules();

			Kept(body, null, rule, unfailing);
		}
	}

	/// <summary>
	/// Walks <paramref name="node"/> for choices in braces; <paramref name="tail"/> is null outside braces, and inside
	/// them whether everything after the node up to the closing brace cannot fail.
	/// </summary>
	void Kept(Node node, bool? tail, RuleSymbol rule, HashSet<RuleSymbol> unfailing)
	{
		// As deep as the rule's own tree, which the parser bounds; checked all the same, as every walk here is (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				Kept(node, tail, rule, unfailing);

				return true;
			});

			return;
		}

		switch (node)
		{
			case Node.Atomic(var body):
				Kept(body, true, rule, unfailing);

				break;

			case Node.Sequence(var parts) when tail is not null:
				for (var i = 0; i < parts.Count; i++)
					Kept(parts[i], tail.Value && parts.Skip(i + 1).All(part => Unfailing(part, unfailing)), rule, unfailing);

				break;

			case Node.Choice { Selection: null } choice when tail is not null:
			{
				var alternatives = choice.Nodes;
				var told         = false;

				for (var i = 0; i < alternatives.Count; i++)
				{
					Kept(alternatives[i], tail, rule, unfailing);

					if (told || !tail.Value || i == alternatives.Count - 1 || !Unfailing(alternatives[i], unfailing))
						continue;

					told = true;

					var after = alternatives[i + 1];

					Warn(
						KeptAlternative,
						$"In braces in '{rule.Name}', '{Spelled(alternatives[i])}' cannot fail, reading nothing where " +
						$"nothing else matches, and braces keep the first reading (docs/syntax.md §3.3): '{Spelled(after)}' " +
						$"and every alternative after it {(i + 2 < alternatives.Count ? "are" : "is")} never chosen. Put the " +
						"alternative that may read nothing last, or take the braces off where a later alternative should be " +
						"tried.",
						_alternativesAt.TryGetValue(after, out var at) ? at
							: _alternativesAt.TryGetValue(alternatives[i], out var first) ? first
							: rule.Declaration?.At ?? default);
				}

				break;
			}

			// After a turn the repetition may stop, unless it must take another.
			case Node.Repeat(var body, var min, var max) when tail is not null:
				Kept(body, tail.Value && (max == 1 || min <= 1), rule, unfailing);

				break;

			case Node.Capture or Node.Marked or Node.Construct or Node.Bind when tail is not null:
				foreach (var child in node.Children)
					Kept(child, tail, rule, unfailing);

				break;

			// An opener is read as braces read it, and so is a role pattern at each line step; the body goes on as the rest
			// of the sequence the block stands in.
			case Node.Block block:
				Kept(block.Opener, true, rule, unfailing);

				if (block.RolePattern is { } pattern)
					Kept(pattern, true, rule, unfailing);

				Kept(block.Body, tail, rule, unfailing);

				break;

			// A call is the called rule's own question; a lookahead's reading is not kept, nor is a count's asked.
			case Node.Call:
				break;

			default:
				foreach (var child in node.Children)
					Kept(child, null, rule, unfailing);

				break;
		}

		static string Spelled(Node node)
		{
			const int most = 40;

			var written = node.ToString();

			return written.Length <= most ? written : written.Substring(0, most) + " …";
		}
	}

	/// <summary>The rules that cannot fail: the least set closed under their bodies.</summary>
	HashSet<RuleSymbol> UnfailingRules()
	{
		var holding = new HashSet<RuleSymbol>();
		var changed = true;

		while (changed)
		{
			changed = false;

			foreach (var pair in _bodies)
			{
				if (!holding.Contains(pair.Key) && Unfailing(pair.Value, holding))
				{
					holding.Add(pair.Key);

					changed = true;
				}
			}
		}

		return holding;
	}

	/// <summary>Whether <paramref name="node"/> succeeds wherever it is tried, reading nothing if it must.</summary>
	static bool Unfailing(Node node, HashSet<RuleSymbol> holding)
	{
		// As deep as the rule's own tree, which the parser bounds; checked all the same (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Unfailing(node, holding));

		return node switch
		{
			Node.Empty or Node.Literal { Text.Length: 0 } or Node.Repeat { Min: 0 } or Node.Counted { Min: CountBound.Items(0) } => true,
			Node.Repeat(var body, _, _)                                => Unfailing(body, holding),
			Node.Sequence(var parts)                                   => parts.All(part => Unfailing(part, holding)),
			Node.Choice { Selection: null } choice                     => choice.Nodes.Any(alternative => Unfailing(alternative, holding)),
			Node.Atomic(var body)                                      => Unfailing(body, holding),
			Node.Capture or Node.Marked or Node.Construct or Node.Bind => node.Children.All(child => Unfailing(child, holding)),
			Node.Call(var called, { Count: 0 })                        => holding.Contains(called),
			_                                                          => false,
		};
	}
}
