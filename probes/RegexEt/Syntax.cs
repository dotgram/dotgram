using System;
using System.Collections.Generic;
using System.Globalization;

namespace RegexEt;

// The tree the grammar builds: the pattern as written, before group numbers, options and
// back references are resolved. A group's body is a flat run of pieces, bars and option
// sets, because an option set acts on the rest of its group across `|`, as .NET reads it.

public abstract class Piece;

public sealed class Bar : Piece
{
	public static readonly Bar Instance = new();
}

public sealed class Skip : Piece
{
	public static readonly Skip Instance = new();
}

public sealed class OptionSet(string flags) : Piece
{
	public string Flags { get; } = flags;
}

public sealed class Literal(char value) : Piece
{
	public char Value { get; } = value;
}

public sealed class Dot : Piece;

public sealed class AnchorPiece(char kind) : Piece
{
	public char Kind { get; } = kind;
}

public sealed class Shorthand(char kind) : Piece
{
	public char Kind { get; } = kind;
}

public sealed class Property(bool negated, string name) : Piece
{
	public bool   Negated { get; } = negated;
	public string Name    { get; } = name;
}

public sealed class NumberEscape(string digits) : Piece
{
	public string Digits { get; } = digits;
}

public sealed class NamedReference(string name) : Piece
{
	public string Name { get; } = name;
}

public sealed class ClassPiece(ClassSyntax value) : Piece
{
	public ClassSyntax Value { get; } = value;
}

public enum GroupKind
{
	Capture,
	NonCapture,
	Named,
	Options,
	Atomic,
	Lookahead,
	NegativeLookahead,
	Lookbehind,
	NegativeLookbehind,
}

public sealed class GroupPiece(GroupKind kind, string? name, Piece[] body) : Piece
{
	public GroupKind Kind { get; } = kind;
	public string?   Name { get; } = name;
	public Piece[]   Body { get; } = body;
}

public sealed class ConditionPiece(CondTest test, Piece[] body) : Piece
{
	public CondTest Test { get; } = test;
	public Piece[]  Body { get; } = body;
}

public sealed class CondTest(string? number, string? name, GroupPiece? group)
{
	public string?     Number { get; } = number;
	public string?     Name   { get; } = name;
	public GroupPiece? Group  { get; } = group;
}

public sealed class Quantified(Piece atom, QuantSpec quant) : Piece
{
	public Piece     Atom  { get; } = atom;
	public QuantSpec Quant { get; } = quant;
}

public sealed class QuantSpec(string text, bool lazy)
{
	public string Text { get; } = text;
	public bool   Lazy { get; } = lazy;
}

public sealed class ClassSyntax(bool negated, ClassItem[] items, ClassSyntax? subtraction)
{
	public bool         Negated     { get; } = negated;
	public ClassItem[]  Items       { get; } = items;
	public ClassSyntax? Subtraction { get; } = subtraction;
}

public abstract class ClassItem;

public sealed class ClassChar(char value) : ClassItem
{
	public char Value { get; } = value;
}

public sealed class ClassRange(char low, char high) : ClassItem
{
	public char Low  { get; } = low;
	public char High { get; } = high;
}

public sealed class ClassShorthand(char kind) : ClassItem
{
	public char Kind { get; } = kind;
}

public sealed class ClassProperty(bool negated, string name) : ClassItem
{
	public bool   Negated { get; } = negated;
	public string Name    { get; } = name;
}

public sealed class ClassTail(char? high, ClassSyntax? subtraction)
{
	public char?        High        { get; } = high;
	public ClassSyntax? Subtraction { get; } = subtraction;
}

// What a class element read: the items it adds, and a subtraction when it ends the class.
public sealed class ClassElement(ClassItem[] items, ClassSyntax? subtraction)
{
	public ClassItem[]  Items       { get; } = items;
	public ClassSyntax? Subtraction { get; } = subtraction;
}

// The helpers the grammar's constructions and guards call.
public static class Build
{
	public static bool IsWordChar(char c)
	{
		if (c == '\u200C' || c == '\u200D')
			return true;

		switch (char.GetUnicodeCategory(c))
		{
			case UnicodeCategory.UppercaseLetter:
			case UnicodeCategory.LowercaseLetter:
			case UnicodeCategory.TitlecaseLetter:
			case UnicodeCategory.ModifierLetter:
			case UnicodeCategory.OtherLetter:
			case UnicodeCategory.NonSpacingMark:
			case UnicodeCategory.DecimalDigitNumber:
			case UnicodeCategory.ConnectorPunctuation:
				return true;
			default:
				return false;
		}
	}

	public static bool IsNotWordChar(char c)
	{
		return !IsWordChar(c);
	}

	// The value of `x` after an option set: on if it is named before a `-`, off after one.
	public static bool XAfter(string flags, int x)
	{
		var on      = true;
		var current = x != 0;

		foreach (var c in flags)
		{
			if (c == '-')
				on = false;
			else if (c == '+')
				on = true;
			else if (c == 'x' || c == 'X')
				current = on;
		}

		return current;
	}

	public static Piece[] Join(Piece[] pieces, Piece[]? tail)
	{
		var list = new List<Piece>(pieces.Length + (tail?.Length ?? 0));

		foreach (var piece in pieces)
		{
			if (piece is not Skip)
				list.Add(piece);
		}

		if (tail != null)
			list.AddRange(tail);

		return list.ToArray();
	}

	public static Piece[] Prepend(string flags, Piece[] rest)
	{
		var list = new List<Piece>(rest.Length + 1) { new OptionSet(flags) };

		list.AddRange(rest);

		return list.ToArray();
	}

	public static Piece Quantify(Piece atom, QuantSpec? quant)
	{
		return quant == null ? atom : new Quantified(atom, quant);
	}

	public static char Octal(string digits)
	{
		var value = 0;

		foreach (var c in digits)
			value = value * 8 + (c - '0');

		return (char)(value & 0xFF);
	}

	public static char Hex(string digits)
	{
		return (char)int.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
	}

	public static char Control(char c)
	{
		if (c >= 'a' && c <= 'z')
			c = (char)(c - 0x20);

		return (char)(c - '@');
	}

	public static ClassSyntax Class(string? negation, ClassElement? first, ClassElement[] rest)
	{
		var items       = new List<ClassItem>();
		var subtraction = (ClassSyntax?)null;

		if (first != null)
		{
			items.AddRange(first.Items);
			subtraction = first.Subtraction;
		}

		foreach (var element in rest)
		{
			items.AddRange(element.Items);
			subtraction ??= element.Subtraction;
		}

		return new ClassSyntax(!string.IsNullOrEmpty(negation), items.ToArray(), subtraction);
	}

	public static ClassElement Single(char c)
	{
		return new ClassElement([new ClassChar(c)], null);
	}

	public static ClassElement Item(ClassItem item)
	{
		return new ClassElement([item], null);
	}

	public static ClassElement AfterAtom(char atom, ClassTail tail)
	{
		if (tail.Subtraction != null)
			return new ClassElement([new ClassChar(atom)], tail.Subtraction);

		if (tail.High != null)
			return new ClassElement([new ClassRange(atom, tail.High.Value)], null);

		return new ClassElement([new ClassChar(atom)], null);
	}

	public static ClassElement Range(char low, char high)
	{
		return new ClassElement([new ClassRange(low, high)], null);
	}

	public static ClassElement RangeSubtraction(char low, ClassSyntax subtraction)
	{
		return new ClassElement([new ClassChar(low)], subtraction);
	}

	public static ClassElement Subtraction(ClassSyntax subtraction)
	{
		return new ClassElement([], subtraction);
	}
}
