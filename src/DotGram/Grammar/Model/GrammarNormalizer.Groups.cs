using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

sealed partial class GrammarNormalizer
{
	/// <summary>
	/// A nested construction owns its captures and value, just like a named rule.
	/// Collection elements take their expected type from the enclosing collection.
	/// </summary>
	void LowerGroupValues()
	{
		for (var i = 0; i < _rules.Count; i++)
		{
			var owner = _rules[i];

			if (!_types.TryGetValue(owner, out var type))
				continue;

			// A trailing switch can build the enclosing rule after a shared prefix.
			// Those constructions keep the prefix captures in their original scope.
			// By value, as a list's Contains asked, and hashed so that a rule of many alternatives
			// is not scanned once for every construction in it.
			var offered = new HashSet<Node>(Fold.Of(_bodies[owner], null));

			if (!Constructs(_bodies[owner]).Any(node => !offered.Contains(node)))
				continue;

			var expected = _language.ElementOf(type) ?? type;

			_bodies[owner] = Visit(_bodies[owner], true);

			Node Visit(Node node, bool alternative)
			{
				// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
				if (DeepStack.Low)
					return DeepStack.Run(() => Visit(node, alternative));

				if (!alternative && ValueAlternatives(node).Any(part => part is Node.Construct && !offered.Contains(part)))
				{
					// Read before the group moves: `_bodies[owner]` is the body as it was until
					// this visit hands back the rebuilt one.
					RefuseCrossing(owner, node, _bodies[owner]);

					var name = owner.Name + "_Group" + _rules.Count;

					while (_rules.Exists(rule => rule.Namespace == owner.Namespace && rule.Name == name))
						name += "_";

					var declaration = owner.Declaration! with
					{
						Name     = name,
						Params   = [],
						Type     = new TypeRef(true, expected, false, owner.Declaration!.At),
						OnFail   = null,
					};
					var group = new RuleSymbol(name, owner.Namespace, declaration);

					_rules.Add(group);
					_bodies[group] = node;
					_types[group] = expected;

					if (_trivia.TryGetValue(owner, out var trivia))
						_trivia[group] = trivia;

					return new Node.Call(group, []);
				}

				var rebuilt = node switch
				{
					Node.Sequence sequence => sequence with { Nodes = sequence.Nodes.Select(part => Visit(part, false)).ToArray() },
					Node.Choice choice     => choice.Rebuild(choice.Nodes.Select(part => Visit(part, alternative)).ToArray()),
					Node.Construct built   => built with { Body = Visit(built.Body, false) },
					Node.Repeat repeat     => repeat with { Body = Visit(repeat.Body, false) },
					Node.Capture capture   => capture with { Body = Visit(capture.Body, false) },
					Node.Atomic atomic     => atomic with { Body = Visit(atomic.Body, alternative) },
					Node.Marked marked     => marked with { Body = Visit(marked.Body, alternative) },
					Node.Lookahead look    => look with { Body = Visit(look.Body, false) },
					Node.Bind bind         => bind with { Body = Visit(bind.Body, false) },
					Node.Counted counted   => counted with { Body = Visit(counted.Body, false) },
					Node.Block block       => block with { Opener = Visit(block.Opener, false), Body = Visit(block.Body, false) },
					_                      => node,
				};

				Carry(node, rebuilt);

				return rebuilt;
			}
		}
	}
}
