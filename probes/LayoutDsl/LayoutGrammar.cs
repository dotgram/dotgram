using DotGram;

namespace LayoutDsl;

// The one-dimensional half of the language. The grammar reads a text line by line and hands back,
// for every picture line, the tokens on it with their offsets: names, markers, sizes and the
// characters boundaries are drawn with. It checks what a line can check alone (the order of name,
// marker and sizes between two boundaries, which characters may stand in a picture) and nothing
// about how lines line up: that is the column pass in Geometry.cs, which reads the offsets.
//
// Two readings: a document (layouts, each closed by `;`, and definitions) and a bare picture, which
// is what a C# string literal holds.
[Gram("""
	@using LayoutDsl;

	// Every space is written down: in a picture a space is a column, not a separator.
	trivia = none

	// ---- a document -----------------------------------------------------------------------

	Document : @DocumentSyntax = items: Items & Sp & Comment? & eof => @(new DocumentSyntax(items))

	Items : @ItemSyntax[] = (LayoutBlock | Definition | Blank)*

	// `Layout Name when wide :`, the picture, and `;` on a line of its own.
	LayoutBlock : @LayoutSyntax
		= Sp & h: Header & lines: PictureLines & Sp & ';' & Sp & Comment? & (Eol | ?=eof)
		  => @(new LayoutSyntax(h.Name, h.Variant, lines, h.Offset))

	Header : @HeaderSyntax
		= "Layout" & ?!NamePart & Sp & name: OptName & Sp & variant: OptVariant & Sp & ':' & Sp & Comment? & Eol
		  => @(new HeaderSyntax(name, variant, parserSpan.Start))

	OptName    : @string = Name?
	OptVariant : @string = Variant?
	Variant    : @string = "when" & ?!NamePart & Sp1 & c: WidthClass => c
	WidthClass : @string = ("regular" | "wide") & ?!NamePart

	PictureLines : @LineSyntax[] = PictureLine*

	PictureLine : @LineSyntax = ?!EndLine & tokens: LineBody & Eol => @(new LineSyntax(parserSpan.Start, tokens))

	EndLine = Sp & ';' & Sp & Comment? & (Eol | eof)

	// `Hdr : Label(text: "Projects")` or `Side : Layout Sidebar`.
	Definition : @DefinitionSyntax
		= Sp & name: NameAt & Sp & ':' & Sp & value: DefValue & Sp & Comment? & (Eol | ?=eof)
		  => @(new DefinitionSyntax(name, value))

	DefValue : @DefValueSyntax
		= "Layout" & ?!NamePart & Sp1 & n: NameAt => @(new DefValueSyntax(true, n, []))
		| t: NameAt & Sp & args: ArgList => @(new DefValueSyntax(false, t, args))

	ArgList  : @ArgSyntax[] = ('(' & Sp & (Arg & Sp & (',' & Sp & Arg & Sp)*)? & ')')?
	Arg      : @ArgSyntax   = n: Name & Sp & ':' & Sp & v: ArgValue => @(new ArgSyntax(n, v))
	ArgValue : @string      = '"' & [^ '"' | '\n' | '\r']* & '"' | Digits & ('.' & Digits)? | Name & ('.' & Name)*

	Blank = Sp & Comment? & Eol

	// ---- a bare picture ---------------------------------------------------------------------

	Picture  : @LineSyntax[] = BareLine* & LastLine & eof
	BareLine : @LineSyntax   = tokens: LineBody & Eol      => @(new LineSyntax(parserSpan.Start, tokens))
	LastLine : @LineSyntax   = tokens: LineBody & ?=eof    => @(new LineSyntax(parserSpan.Start, tokens))

	// ---- a picture line ---------------------------------------------------------------------

	// Cells and boundaries in turn. Between two boundaries: a name (or `.`, an empty cell), a
	// marker, sizes, in that order, each one optional.
	LineBody : @PicToken[] = Segment & (Walls & Segment)* & Comment?
	Segment  : @PicToken[] = Sp & (Head & Sp)? & (Mark & Sp)? & (Size & Sp)*
	Walls    : @PicToken[] = { Wall+ }

	Head : @PicToken
		= n: Name           => @(new PicToken(PicKind.Name, n, parserSpan.Start))
		| '.' & ?!'.'       => @(new PicToken(PicKind.Dot, ".", parserSpan.Start))

	// `<` start, `>` end, `><` centre, `<>` fill; `/\` top and `\/` bottom, written on a line of their own.
	Mark : @PicToken = ("<>" | "><" | '<' | '>' | '/' & '\\' | '\\' & '/' & ?!'/') => @(new PicToken(PicKind.Mark, parserText, parserSpan.Start))

	// 200 (fixed), 2* or * (a share of what is left), 120..300, 120.. or ..300 (bounds).
	Size : @PicToken = { Digits? & ".." & Digits? | Digits & '*' | '*' | Digits }
	                   => @(new PicToken(PicKind.Size, parserText, parserSpan.Start))

	// | fixed and : draggable between columns; - fixed and = draggable between rows; + a junction.
	Wall : @PicToken = ['|' | ':' | '-' | '=' | '+'] => @(new PicToken(PicKind.Wall, parserText, parserSpan.Start))

	// ---- words ------------------------------------------------------------------------------

	NameAt : @Located = n: Name => @(new Located(n, parserSpan.Start))

	Name     : @string = ?!(Keyword & ?!NamePart) & Word
	Keyword  = "Layout" | "when"
	Word     : @string = { NameStart & NamePart* }
	NameStart = ['A'..'Z' | 'a'..'z' | '_']
	NamePart  = ['A'..'Z' | 'a'..'z' | '0'..'9' | '_']
	Digits    = { ['0'..'9']+ }

	Comment = "//" & [^ '\n' | '\r']*
	Sp      = { [' ']* }
	Sp1     = { [' ']+ }
	Eol     = { eol }

	parse Document
	parse Picture
	""")]
public static partial class LayoutGrammar;

/// <summary>What one token on a picture line is.</summary>
public enum PicKind
{
	Name,
	Dot,
	Mark,
	Size,
	Wall,
}

/// <summary>A token of a picture line and the offset of its first character in the parsed text.</summary>
public sealed record PicToken(PicKind Kind, string Text, int Offset);

/// <summary>A picture line: where it begins in the text and the tokens on it.</summary>
public sealed record LineSyntax(int Start, PicToken[] Tokens);

/// <summary>A name and where it was written.</summary>
public sealed record Located(string Text, int Offset);

public sealed record HeaderSyntax(string Name, string Variant, int Offset);

public abstract record ItemSyntax;

public sealed record LayoutSyntax(string Name, string Variant, LineSyntax[] Lines, int Offset) : ItemSyntax;

public sealed record DefinitionSyntax(Located Name, DefValueSyntax Value) : ItemSyntax;

public sealed record DefValueSyntax(bool IsLayout, Located Name, ArgSyntax[] Args);

public sealed record ArgSyntax(string Name, string Value);

public sealed record DocumentSyntax(ItemSyntax[] Items);
