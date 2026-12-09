namespace MdProbe;

// The delimiter-stack algorithm of the CommonMark appendix ("process emphasis"), over the
// inline tokens the grammar produced. Written from the specification's description.
public static class Emphasis
{
	public enum Kind
	{
		Text,
		Code,
		Hard,
		Soft,
		Em,
		Strong,
	}

	public sealed class Node
	{
		public Kind   Kind;
		public string Text = "";
		public Node?  Next;
		public Node?  Prev;
		public Node?  Child;
	}

	sealed class Delimiter
	{
		public required Node Node;
		public char          Char;
		public int           Length;
		public int           Original;
		public bool          CanOpen;
		public bool          CanClose;
		public Delimiter?    Prev;
		public Delimiter?    Next;
	}

	public static Node? Process(Inline[] inlines)
	{
		Node?      head  = null;
		Node?      tail  = null;
		Delimiter? stack = null;   // top
		Delimiter? first = null;

		foreach (var inline in inlines)
		{
			var node = new Node();

			switch (inline)
			{
				case Text t:
					node.Kind = Kind.Text;
					node.Text = t.Value;
					break;

				case CodeSpan c:
					node.Kind = Kind.Code;
					node.Text = c.Value;
					break;

				case HardBreak:
					node.Kind = Kind.Hard;
					break;

				case SoftBreak:
					node.Kind = Kind.Soft;
					break;

				case DelimRun d:
					node.Kind = Kind.Text;
					node.Text = new string(d.Char, d.Length);
					break;
			}

			node.Prev = tail;

			if (tail == null)
			{
				head = node;
			}
			else
			{
				tail.Next = node;
			}

			tail = node;

			if (inline is DelimRun run)
			{
				var delimiter = new Delimiter
				{
					Node     = node,
					Char     = run.Char,
					Length   = run.Length,
					Original = run.Length,
					CanOpen  = run.CanOpen,
					CanClose = run.CanClose,
					Prev     = stack,
				};

				if (stack != null)
				{
					stack.Next = delimiter;
				}
				else
				{
					first = delimiter;
				}

				stack = delimiter;
			}
		}

		head = Run(head, first);

		return head;
	}

	// openers_bottom, keyed by char, closer length mod 3 and whether the closer can open.
	static Node? Run(Node? head, Delimiter? first)
	{
		var bottoms = new Dictionary<(char, int, bool), Delimiter?>();
		var current = first;

		while (current != null)
		{
			if (!current.CanClose)
			{
				current = current.Next;
				continue;
			}

			var key    = (current.Char, current.Original % 3, current.CanOpen);
			var bottom = bottoms.TryGetValue(key, out var b) ? b : null;
			var opener = current.Prev;
			var found  = false;

			while (opener != null && opener != bottom)
			{
				if (opener.Char == current.Char && opener.CanOpen)
				{
					var odd = (opener.CanClose || current.CanOpen)
					       && (opener.Original + current.Original) % 3 == 0
					       && !(opener.Original % 3 == 0 && current.Original % 3 == 0);

					if (!odd)
					{
						found = true;
						break;
					}
				}

				opener = opener.Prev;
			}

			if (found)
			{
				var use = opener!.Length >= 2 && current.Length >= 2 ? 2 : 1;

				opener.Length  -= use;
				current.Length -= use;
				opener.Node.Text  = opener.Node.Text.Substring(use);
				current.Node.Text = current.Node.Text.Substring(use);

				// Wrap the nodes strictly between opener and closer.
				var wrap = new Node { Kind = use == 2 ? Kind.Strong : Kind.Em };
				var from = opener.Node.Next;
				var to   = current.Node.Prev;

				if (from != current.Node)
				{
					wrap.Child = from;
					from!.Prev = null;
					to!.Next   = null;
				}

				wrap.Prev         = opener.Node;
				wrap.Next         = current.Node;
				opener.Node.Next  = wrap;
				current.Node.Prev = wrap;

				// Remove delimiters between.
				opener.Next  = current;
				current.Prev = opener;

				if (opener.Length == 0)
				{
					head = Unlink(head, opener.Node);
					Remove(opener);
				}

				if (current.Length == 0)
				{
					head = Unlink(head, current.Node);

					var next = current.Next;

					Remove(current);
					current = next;
				}
			}
			else
			{
				bottoms[key] = current.Prev;

				var next = current.Next;

				if (!current.CanOpen)
				{
					Remove(current);
				}

				current = next;
			}
		}

		return head;
	}

	static Node? Unlink(Node? head, Node node)
	{
		if (node.Prev != null)
		{
			node.Prev.Next = node.Next;
		}
		else
		{
			head = node.Next;
		}

		if (node.Next != null)
		{
			node.Next.Prev = node.Prev;
		}

		return head;
	}

	static void Remove(Delimiter d)
	{
		if (d.Prev != null)
		{
			d.Prev.Next = d.Next;
		}

		if (d.Next != null)
		{
			d.Next.Prev = d.Prev;
		}
	}
}
