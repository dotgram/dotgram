using System;
using System.Collections.Generic;

namespace RegexEt;

// The resolved tree: what the pattern means once options, group numbers and references are
// settled. The matcher compiles this, and only this.

public abstract class Node;

public sealed class EmptyNode : Node
{
	public static readonly EmptyNode Instance = new();
}

public sealed class SetNode(CharSet set) : Node
{
	public CharSet Set { get; } = set;
}

public sealed class ConcatNode(Node[] items) : Node
{
	public Node[] Items { get; } = items;
}

public sealed class AlternateNode(Node[] items) : Node
{
	public Node[] Items { get; } = items;
}

public sealed class LoopNode(Node body, int min, int max, bool lazy) : Node
{
	public Node Body { get; } = body;
	public int  Min  { get; } = min;
	public int  Max  { get; } = max;
	public bool Lazy { get; } = lazy;
}

// A group that captures. `Uncapture` is the group a balancing group takes a capture back from,
// -1 for an ordinary one; `Number` is -1 for `(?<-name>…)`, which captures nothing itself.
public sealed class CaptureNode(int number, int uncapture, Node body) : Node
{
	public int  Number    { get; } = number;
	public int  Uncapture { get; } = uncapture;
	public Node Body      { get; } = body;
}

public sealed class AtomicNode(Node body) : Node
{
	public Node Body { get; } = body;
}

public sealed class LookNode(Node body, bool behind, bool negative) : Node
{
	public Node Body     { get; } = body;
	public bool Behind   { get; } = behind;
	public bool Negative { get; } = negative;
}

public enum AnchorKind
{
	Beginning,      // \A, ^ without Multiline
	Bol,            // ^ with Multiline
	End,            // \z
	EndZ,           // \Z, $ without Multiline
	Eol,            // $ with Multiline
	Start,          // \G
	Boundary,       // \b
	NonBoundary,    // \B
}

public sealed class AnchorNode(AnchorKind kind) : Node
{
	public AnchorKind Kind { get; } = kind;
}

public sealed class BackReferenceNode(int number, bool ignoreCase) : Node
{
	public int  Number     { get; } = number;
	public bool IgnoreCase { get; } = ignoreCase;
}

public sealed class ReferenceConditionNode(int number, Node yes, Node no) : Node
{
	public int  Number { get; } = number;
	public Node Yes    { get; } = yes;
	public Node No     { get; } = no;
}

public sealed class ExpressionConditionNode(Node test, Node yes, Node no) : Node
{
	public Node Test { get; } = test;
	public Node Yes  { get; } = yes;
	public Node No   { get; } = no;
}

public sealed class ResolvedPattern(Node root, int[] groupNumbers, Dictionary<string, int> names)
{
	public Node                    Root         { get; } = root;
	public int[]                   GroupNumbers { get; } = groupNumbers;
	public Dictionary<string, int> Names        { get; } = names;
}

public sealed class PatternException(string message) : ArgumentException(message);
