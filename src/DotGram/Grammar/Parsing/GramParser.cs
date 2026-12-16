using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DotGram.Grammar.Parsing;

/// <summary>
/// Turns tokens into a syntax tree, following the productions in docs/syntax.md §10.
/// </summary>
/// <remarks>
/// <para>
/// Diagnostics come before everything else. The parser never stops at the first
/// problem: on an error it reports it with a span pointing at the offending token,
/// then skips to the next declaration boundary and carries on, so one broken rule
/// costs one message rather than the rest of the file.
/// </para>
/// <para>
/// A declaration boundary is recognizable without any layout rule: an identifier
/// followed by <c>=</c>, <c>:</c> or <c>(</c> can only start a rule, because every
/// operand needs an explicit connector and no expression can end there.
/// </para>
/// </remarks>
sealed partial class GramParser
{
	public const string ExpectedToken       = "GRAM2001";
	public const string ExpectedDeclaration = "GRAM2002";
	public const string ExpectedExpression  = "GRAM2003";
	public const string ExpectedName        = "GRAM2004";
	public const string InvalidCount        = "GRAM2005";

	/// <summary>The largest strength <c>&lt;&lt;</c> or <c>&gt;&gt;</c> may state (GRAM2005).</summary>
	public const int MaxBindingPower        = 9999;
	public const string NamespaceNeedsWith  = "GRAM2006";
	public const string PublicationNeedsName = "GRAM2007";
	public const string PublicationTypeOnRule = "GRAM2008";

	/// <summary>A condition after <c>when</c> whose operand is not followed by <c>is</c>.</summary>
	public const string ExpectedIs           = "GRAM2009";

	/// <summary>A length <c>#q</c> standing anywhere but inside count braces.</summary>
	public const string LengthOutsideCount   = "GRAM2010";

	/// <summary>Something nested more than <see cref="MaxNesting"/> levels deep (GRAM2011).</summary>
	public const string NestedTooDeep        = "GRAM2011";

	/// <summary>
	/// <c>positional</c> on a directive that has no forms read from a position: a <c>find</c> or a
	/// <c>yield</c>.
	/// </summary>
	public const string PositionalWithout    = "GRAM2012";

	/// <summary>The words before a directive's verb out of order or repeated.</summary>
	public const string ModifierOrder        = "GRAM2013";

	/// <summary>
	/// A character range with no character after its <c>..</c> (<c>['a'..]</c>), or one written
	/// outside the brackets of an element set (<c>'a'..'z'</c>).
	/// </summary>
	public const string MalformedRange       = "GRAM2014";

	/// <summary>A case-insensitive character as an element of a set or a bound of a range: <c>['a'i]</c>.</summary>
	public const string CaseInsensitiveElement = "GRAM2015";

	/// <summary>Type arguments after a name of the grammar rather than a C# one: <c>B&lt;int&gt;</c>.</summary>
	public const string TypeArgumentsOnGrammarName = "GRAM2016";

	/// <summary>A second quantifier on one operand: <c>'a'*?</c>, <c>'a'+*</c>.</summary>
	public const string SecondQuantifier     = "GRAM2017";

	/// <summary>A <c>using</c> after the first declaration of its file or block.</summary>
	public const string UsingAfterDeclaration = "GRAM2019";

	/// <summary>
	/// Something in a <c>switch</c>'s braces that is not a <c>case</c> label, a <c>default</c> or a body,
	/// or a label that is not a whole number or a string, or a number too large for one.
	/// </summary>
	public const string SwitchLabelExpected  = "GRAM2020";

	/// <summary>A <c>switch</c> label written twice.</summary>
	public const string SwitchLabelTwice     = "GRAM2021";

	/// <summary>A <c>switch</c> whose labels are numbers and strings both.</summary>
	public const string SwitchLabelsMixed    = "GRAM2022";

	/// <summary>A <c>switch</c> with no case, or with labels and no body after them.</summary>
	public const string SwitchEmpty          = "GRAM2023";

	/// <summary>A side of <c>is</c> with a quantifier: <c>when Version is ['0'..'9']+</c>.</summary>
	public const string QuantifiedSideOfIs   = "GRAM2024";

	/// <summary>
	/// <c>true</c>, <c>false</c> or <c>null</c> naming something, or standing as an operand. The three
	/// are reserved and mean nothing in a grammar yet, so that they can be given a meaning without
	/// breaking a grammar that used one as a name.
	/// </summary>
	public const string ReservedWord         = "GRAM2025";

	/// <summary>
	/// A C# alias of a sequence type, <c>@using R = Ns.Item[];</c>: a sequence is written where it is wanted, as
	/// <c>@R[]</c>, and is not a name of its own.
	/// </summary>
	public const string SequenceAlias        = "GRAM2026";

	/// <summary>
	/// A recognizer's read-length mark that is malformed or misplaced: <c>@Op:*</c> (written <c>@{Op:*}</c>),
	/// <c>@Op:{3}</c>, a marked hook repeated without braces (<c>@Op:++</c> for <c>@{Op:+}+</c>), braces after
	/// <c>@</c> without a mark, or a mark where a value goes.
	/// </summary>
	public const string ReadLengthMark       = "GRAM2027";

	/// <summary>
	/// A block binding written wrongly (<c>GramParser.LineBlocks.cs</c>): more than one operand before its
	/// <c>as</c>, no <c>as</c>, a role that is none of the three, nothing after <c>in</c>, <c>~</c> after the
	/// short form, or <c>recover</c> on what opens the block. Reported only where line blocks are read, and
	/// not in the reference until they are published (<see cref="DiagnosticCatalog.Internal"/>).
	/// </summary>
	public const string MalformedBlockBinding = "GRAM2028";

	/// <summary>
	/// A block binding where an operand is read — right of <c>~</c>, after a capture's <c>:</c>, under a
	/// look-ahead, as what <c>recover</c> skips to — or with a quantifier, <c>with</c> or <c>recover</c> after
	/// its role. Internal as <see cref="MalformedBlockBinding"/> is.
	/// </summary>
	public const string BlockBindingNotOperand = "GRAM2029";

	/// <summary>
	/// The deepest the parser goes into what nests: an operand inside another (a group, braces, a
	/// lookahead, a capture, a binding, a call's arguments, a rebinding, a switch), a condition's
	/// parentheses, a C# type's arguments, a namespace inside another — one level each, so a group
	/// is two, itself and what it holds.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The parser is recursive descent, and every stage after it takes a rule apart by recursion over
	/// its tree — the binder, the lowering and its checks — so how deep one rule may nest is bounded
	/// here, by a number and not by whatever stack the host happened to give the generator. A chain
	/// of rules calling each other is another matter and is not bounded: the walks that follow calls
	/// keep stacks of their own, or carry on on another (DeepStack).
	/// </para>
	/// <para>
	/// Far above anything written by hand: sixty-three groups inside each other are read, and no
	/// grammar in this repository goes past a dozen levels. A rule nested deeper is better written
	/// as rules calling each other.
	/// </para>
	/// </remarks>
	public const int MaxNesting = 128;

	/// <summary>How deep the operand being read stands (<see cref="MaxNesting"/>).</summary>
	int _nesting;

	/// <summary>Whether the rule being read was told it went past <see cref="MaxNesting"/> (GRAM2011).</summary>
	bool _toldDeep;

	readonly TokenList            _tokens;
	readonly List<GramDiagnostic> _diagnostics = [];

	/// <summary>
	/// Whether line blocks are read (<see cref="GrammarOptions.LineBlocks"/>). Nothing is read
	/// differently for it yet.
	/// </summary>
	readonly bool _lineBlocks;

	int _index;

	/// <summary>
	/// Set when a required operand was missing. Composition loops stop looking at it,
	/// so a broken expression abandons its own rule instead of swallowing the name of
	/// the next one — a bare identifier is, after all, a perfectly good reference.
	/// </summary>
	bool _panic;

	GramParser(TokenList tokens, bool lineBlocks)
	{
		_tokens     = tokens;
		_lineBlocks = lineBlocks;
	}

	/// <summary>The name of the language the host fragments are written in, for what is said of one.</summary>
	string HostLanguage => _tokens.Wording.Name;

	/// <param name="tokens">The grammar's tokens.</param>
	/// <param name="lineBlocks">
	/// Whether line blocks are read (<see cref="GrammarOptions.LineBlocks"/>); off for every caller but the
	/// compiler, which passes its option.
	/// </param>
	public static ParseResult Parse(TokenList tokens, bool lineBlocks = false)
	{
		if (tokens is null)
			throw new ArgumentNullException(nameof(tokens));

		var parser = new GramParser(tokens, lineBlocks);
		var file   = parser.ParseFile();

		return new ParseResult(file, [.. tokens.Diagnostics, .. parser._diagnostics]) { Pragmas = tokens.Pragmas };
	}

	// ── Token access ─────────────────────────────────────────────────────────────

	Token Current => _tokens[_index];
	Token Next    => _index + 1 < _tokens.Count ? _tokens[_index + 1] : _tokens[_tokens.Count - 1];
	Token AfterNext => _index + 2 < _tokens.Count ? _tokens[_index + 2] : _tokens[_tokens.Count - 1];

	bool AtEnd => Current.Kind == TokenKind.EndOfFile;

	Token Take()
	{
		return AtEnd ? Current : _tokens[_index++];
	}

	bool At(TokenKind kind)
	{
		return Current.Kind == kind;
	}

	bool AtKeyword(string keyword)
	{
		return Current.Kind == TokenKind.Identifier && Current.Value == keyword;
	}

	bool TakeIf(TokenKind kind)
	{
		if (!At(kind))
			return false;

		_index++;

		return true;
	}

	bool TakeIfKeyword(string keyword)
	{
		if (!AtKeyword(keyword))
			return false;

		_index++;

		return true;
	}

	/// <summary>
	/// Whether a contextual word stands here that goes on with what was just read — <c>with</c>,
	/// <c>recover</c>, <c>as</c>, <c>and</c> … — rather than naming a rule declared after it.
	/// </summary>
	/// <remarks>
	/// The words are names everywhere else, and a rule may be called <c>with</c>. Declared on the line
	/// after an operand, it used to be read as the operand's <c>with</c>, and the declaration was lost
	/// in a message about the rebinding it was not. A word that begins a rule's head is the rule's,
	/// here as it is at the top of a file (<see cref="StartsRule"/>), which needs no rule about lines:
	/// no rebinding, recovery or condition goes on with an <c>=</c>.
	/// </remarks>
	bool AtSuffixKeyword(string keyword)
	{
		return AtKeyword(keyword) && !StartsRule();
	}

	bool TakeIfSuffixKeyword(string keyword)
	{
		if (!AtSuffixKeyword(keyword))
			return false;

		_index++;

		return true;
	}

	/// <summary>
	/// The span from <paramref name="start"/> to the end of the last token taken. Not to
	/// the next token: with the standard library spliced after the author's text, the next
	/// token past a grammar's last is the library's wrapper, and a squiggle under a name
	/// should not run on into the line break after it.
	/// </summary>
	Location From(int start)
	{
		var end = _index > 0 ? _tokens[_index - 1].Position + _tokens[_index - 1].Length : start;

		return new(start, Math.Max(0, end - start));
	}

	void Report(string id, string message)
	{
		Report(id, message, new Location(Current.Position, Math.Max(Current.Length, 1)));
	}

	void Report(string id, string message, Location at)
	{
		_diagnostics.Add(new GramDiagnostic(id, message, at.Position, at.Length, GramSeverity.Error));
	}

	void Expect(TokenKind kind)
	{
		if (At(kind))
			Take();
		else
			Report(ExpectedToken, $"Expected '{kind.Spelling() ?? kind.ToString()}'.");
	}

	string ExpectName(string kind)
	{
		RefuseReservedName(Current, kind);

		return ExpectName();
	}

	string ExpectName()
	{
		if (At(TokenKind.Identifier))
			return Take().Value!;

		Report(ExpectedName, "Expected a name.");

		return "";
	}

	static bool IsReservedWord(Token token)
	{
		return token.Kind is TokenKind.Identifier or TokenKind.BindingName or TokenKind.LengthName &&
			token.Value is "true" or "false" or "null";
	}

	/// <summary>A reserved word where a name is declared; <paramref name="kind"/> says what it would name.</summary>
	void RefuseReservedName(Token token, string kind)
	{
		if (IsReservedWord(token))
			Report(
				ReservedWord,
				$"'{token.Value}' is reserved in a grammar and cannot name {kind}; rename it (for example '{token.Value}Value').",
				new Location(token.Position, token.Length));
	}

	/// <summary>A reserved word where an operand is read.</summary>
	void RefuseReservedOperand(Token token)
	{
		if (IsReservedWord(token))
			Report(
				ReservedWord,
				$"'{token.Value}' is reserved in a grammar and has no meaning in a grammar yet. Write it as a literal " +
				$"('{token.Value}') to match the text.",
				new Location(token.Position, token.Length));
	}

	/// <summary>A qualified name, dots and all: <c>System.Text</c>, <c>Lexical.Token</c>.</summary>
	string ExpectQualifiedName()
	{
		var name = ExpectName();

		while (At(TokenKind.Dot))
		{
			Take();
			name += "." + ExpectName();
		}

		return name;
	}

	// ── File and declarations ────────────────────────────────────────────────────

	GrammarFile ParseFile()
	{
		var usings       = new List<Using>();
		var declarations = new List<Decl>();

		while (AtUsing())
			usings.Add(ParseUsing());

		// An end-of-file token that is not the last one ends the author's text, and what follows is
		// the library spliced on after it. Nothing the author left open reaches past it: every loop
		// below stops at an end of file, so the library is read as a text of its own.
		for (;;)
		{
			while (!AtEnd)
			{
				var before      = _index;
				var declaration = ParseDeclaration();

				// Before the directive that lifted them, so the block reads in the order it
				// was written: what the expression became, and then its publication.
				declarations.AddRange(_lifted);
				_lifted.Clear();

				if (declaration is not null)
					declarations.Add(declaration);

				// Nothing consumed means the current token starts nothing at all; skipping
				// it is what keeps the loop from spinning on the same diagnostic.
				if (_index == before)
					SkipToDeclaration();
			}

			if (_index + 1 >= _tokens.Count)
				break;

			_index++;
		}

		return new GrammarFile(usings, declarations, new Location(0, _tokens[_tokens.Count - 1].Position));
	}

	/// <remarks>
	/// Not where a rule called <c>using</c> is declared: <c>using on fail "…" = …</c> has a word after
	/// <c>using</c> too, and its head says it is a rule (<see cref="StartsRule"/>).
	/// </remarks>
	bool AtUsing()
	{
		return AtKeyword("using") && Next.Kind == TokenKind.Identifier && !StartsRule() ||
		At(TokenKind.At) && Next.Kind == TokenKind.Identifier && Next.Value == "using";
	}

	Using ParseUsing()
	{
		var start    = Current.Position;
		var isHost   = TakeIf(TokenKind.At);

		Take();                                     // `using`

		// `@using R = Ns.Type;` gives a C# type a name of its own, as C#'s own alias does. Only a C#
		// import can be one: a grammar namespace is named by the rules it holds.
		if (isHost && Current.Kind == TokenKind.Identifier && Next.Kind == TokenKind.Equals)
		{
			var alias = ExpectName();

			Take();                                 // `=`

			var target = ParseType(withinHost: true);

			Expect(TokenKind.Semicolon);

			// A sequence is a spelling the grammar's stages read element by element, which a name standing for
			// one would hide from them: `@R[]` says it where it is wanted.
			if (target.IsSequence)
				Report(
					SequenceAlias,
					$"'@using {alias} = {target.Name}[];' names a sequence, which an alias does not: alias '{target.Name}' " +
					$"and write '@{alias}[]' where the sequence is meant.",
					From(start));

			return new Using(isHost, target.Name + (target.IsSequence ? "[]" : ""), From(start)) { Alias = alias };
		}

		var name = ExpectQualifiedName();

		Expect(TokenKind.Semicolon);

		return new Using(isHost, name, From(start));
	}

	Decl? ParseDeclaration()
	{
		if (AtKeyword("namespace") && Next.Kind == TokenKind.Identifier && !StartsRule())
			return ParseNamespace();

		// An import is read before the first declaration, at the head of the file or of a namespace's
		// block. One written later used to be read as a rule called `using` and told that it lacked
		// its `=`: said as what it is, and read past.
		if (AtUsing())
		{
			var at     = Current.Position;
			var import = ParseUsing();

			Report(
				UsingAfterDeclaration,
				$"'{(import.IsHost ? "@using" : "using")} {(import.Alias is null ? "" : import.Alias + " = ")}{import.Name};' stands before the first declaration of its file " +
				"or namespace block, with the other imports: move it up.",
				From(at));

			return null;
		}

		if (AtPublication())
			return Published(ParsePublication());

		if (AtModifiers())
			return Published(ParseModified());

		// `context : @T` and nothing after it. A body would have made it a rule called
		// `context`, which stays perfectly writable — that is what `StartsRule` decides,
		// and it is asked first.
		if (AtKeyword("context") && Next.Kind == TokenKind.Colon && !StartsRule())
			return ParseContext();

		if (AtKeyword("state") && Next.Kind == TokenKind.Colon && !StartsRule())
			return ParseState();

		if (At(TokenKind.Identifier))
			return ParseRule();

		Report(ExpectedDeclaration, "Expected a rule, a namespace or a publication directive.");

		return null;
	}

	/// <summary>
	/// Whether the current identifier starts a rule rather than being a contextual
	/// keyword — the check that lets `namespace`, `parse` and the rest stay ordinary names.
	/// </summary>
	bool StartsRule()
	{
		if (!At(TokenKind.Identifier))
			return false;

		// `Name?` — a rule that may give back (§4) — is the same head with `?` after the name.
		var head = _index + 1;

		if (KindAt(head) == TokenKind.Question)
			head++;

		return EqualsAt(head) || StartsParameterizedRule(head) || StartsTypedRule(head);
	}

	/// <summary>
	/// Whether the `=` of a rule's head stands at <paramref name="at"/>, or after an <c>on fail "…"</c>
	/// that stands there (<see cref="ParseOnFail"/>): the one clause a head may have between its type
	/// and its body.
	/// </summary>
	bool EqualsAt(int at)
	{
		if (KindAt(at) == TokenKind.Identifier && _tokens[at].Value == "on" &&
			KindAt(at + 1) == TokenKind.Identifier && _tokens[at + 1].Value == "fail" &&
			KindAt(at + 2) == TokenKind.String)
			at += 3;

		return KindAt(at) == TokenKind.Equals;
	}

	TokenKind KindAt(int at)
	{
		return at < _tokens.Count ? _tokens[at].Kind : TokenKind.EndOfFile;
	}

	/// <summary>
	/// Whether an identifier followed by <c>(</c> is a rule taking parameters rather than
	/// a directive whose operand is parenthesized.
	/// </summary>
	/// <remarks>
	/// The two are the same until the parenthesis closes — <c>parse (item) = item</c>
	/// declares a rule called <c>parse</c>, and <c>parse ('a' | 'b') as Ab</c> publishes a
	/// choice — so what settles it is the <c>=</c> or the <c>: Type</c> that a declaration
	/// has after its parameters and a directive does not. Scanned to the matching
	/// parenthesis, which is a bounded look and the only one this decision needs.
	/// </remarks>
	bool StartsParameterizedRule(int head)
	{
		if (KindAt(head) != TokenKind.OpenParen)
			return false;

		var at    = head + 1;
		var depth = 1;

		while (at < _tokens.Count && depth > 0 && _tokens[at].Kind != TokenKind.EndOfFile)
		{
			if (_tokens[at].Kind == TokenKind.OpenParen)  depth++;
			if (_tokens[at].Kind == TokenKind.CloseParen) depth--;

			at++;
		}

		// The whole `: Type =` where there is a type, as for a rule without parameters: a `:` alone
		// follows a publication's rebindings too, `parse X with (A = B) : @T`, where `with` is a word
		// and not a rule (AtSuffixKeyword).
		return at < _tokens.Count && (EqualsAt(at) || StartsTypedRule(at));
	}

	/// <summary>
	/// Whether the current identifier begins a typed rule rather than a capture left in
	/// the wreckage of a broken expression. Recovery needs the whole <c>: Type =</c>
	/// prefix: <c>date: Digit{4}</c> inside a rule is otherwise indistinguishable from a
	/// declaration at the colon and produces a second cascade.
	/// </summary>
	bool StartsTypedRule(int head)
	{
		if (KindAt(head) != TokenKind.Colon)
			return false;

		var at = head + 1;

		if (KindAt(at) == TokenKind.At)
			at++;

		if (KindAt(at) != TokenKind.Identifier)
			return false;

		at++;

		while (KindAt(at) == TokenKind.Dot && KindAt(at + 1) == TokenKind.Identifier)
			at += 2;

		// A C# type may be generic (`@List<string>`), its arguments in turn types: names, dots,
		// commas, brackets and nested angle brackets, up to the bracket that closes the list.
		if (KindAt(at) == TokenKind.Less)
		{
			var depth = 0;

			do
			{
				switch (KindAt(at))
				{
					case TokenKind.Less:
						depth++;
						break;
					case TokenKind.Greater:
						depth--;
						break;
					case TokenKind.Identifier or TokenKind.Dot or TokenKind.Comma or TokenKind.At or
						TokenKind.OpenBracket or TokenKind.CloseBracket or TokenKind.Question:
						break;
					default:
						return false;
				}

				at++;
			}
			while (depth > 0);
		}

		// A value that may be absent (§4.1): `@Model.Rule?`, and an array of such, `@Model.Rule?[]`.
		if (KindAt(at) == TokenKind.Question)
			at++;

		if (KindAt(at) == TokenKind.OpenBracket && KindAt(at + 1) == TokenKind.CloseBracket)
			at += 2;

		return EqualsAt(at);
	}

	/// <summary>
	/// Whether a publication directive begins here rather than a rule that happens to be
	/// called <c>parse</c> or <c>find</c>.
	/// </summary>
	/// <remarks>
	/// What follows is an operand now and not only a name, so this asks whether one can
	/// begin there — which is every token an expression may open with. <c>StartsRule</c>
	/// still has the first word: <c>parse = 'x'</c> and <c>parse(item) = …</c> are a rule
	/// named <c>parse</c>, because that is what an <c>=</c> or a parameter list after the
	/// word means anywhere else in the language.
	/// </remarks>
	bool AtPublication()
	{
		return !StartsRule() &&
		(AtKeyword("parse") || AtKeyword("find")) &&
		Next.Kind is
			TokenKind.Identifier or TokenKind.OpenParen or TokenKind.OpenBracket or
			TokenKind.OpenBrace or TokenKind.At or
			TokenKind.Character or TokenKind.String or
			TokenKind.CaseInsensitiveCharacter or TokenKind.CaseInsensitiveString;
	}

	/// <summary>
	/// The words a directive's methods are declared with, where a directive follows them (§6):
	/// <c>public</c>, <c>internal</c> or <c>private</c>, and <c>positional</c>.
	/// </summary>
	/// <remarks>
	/// Only there. Everywhere else the four are ordinary words, so a rule called
	/// <c>internal</c> or <c>positional</c> stays one — which is the same bargain <c>parse</c>
	/// and <c>find</c> themselves make with <see cref="StartsRule"/>. Every word up to the verb
	/// is taken here, in whatever order it was written, so that a wrong order is said as one
	/// rather than read as a rule that does not parse.
	/// </remarks>
	bool AtModifiers()
	{
		if (!IsModifier(_index) || StartsRule())
			return false;

		var at = _index + 1;

		while (IsModifier(at))
			at++;

		return KindAt(at) == TokenKind.Identifier && _tokens[at].Value is "parse" or "find";
	}

	bool IsModifier(int at)
	{
		return KindAt(at) == TokenKind.Identifier &&
			_tokens[at].Value is "public" or "internal" or "private" or "positional";
	}

	/// <summary>Where the last directive read ended, as a token index; -1 before the first.</summary>
	int _publishedEnd = -1;

	Decl Published(Decl directive)
	{
		_publishedEnd = _index;

		return directive;
	}

	/// <summary>Whether nothing but spaces stands between two tokens; false where the text is not known.</summary>
	bool OnOneLine(Token before, Token after)
	{
		if (_tokens.Text is not { } text)
			return false;

		for (var at = before.Position + before.Length; at < after.Position && at < text.Length; at++)
			if (text[at] is '\n' or '\r')
				return false;

		return true;
	}

	/// <summary>
	/// The modifiers <see cref="AtModifiers"/> found, and the directive after them. One order: the
	/// access first, then <c>positional</c>; each at most once (GRAM2013).
	/// </summary>
	Decl ParseModified()
	{
		// Written after a directive on its own line, as `stream` is, the word would be read as the
		// next directive's, which is a method nobody asked for: said where it stands instead.
		if (_index == _publishedEnd && _index > 0 && OnOneLine(_tokens[_index - 1], Current))
			Report(
				ModifierOrder,
				$"'{Current.Value}' goes before the verb of its own directive, at the start of the line: " +
					$"'{Current.Value} parse …'.",
				new Location(Current.Position, Current.Length));

		var from       = Current.Position;
		var positions  = new List<int>();
		var positional = (int?)null;

		PublishAccess? access = null;
		string?        said   = null;

		while (!AtKeyword("parse") && !AtKeyword("find"))
		{
			var word  = Take();
			var where = new Location(word.Position, word.Length);

			positions.Add(word.Position);

			if (word.Value == "positional")
			{
				if (positional is not null)
					Report(ModifierOrder, "'positional' is written once.", where);

				positional ??= word.Position;

				continue;
			}

			if (said is not null)
			{
				Report(
					ModifierOrder,
					$"A directive has one access, and '{said}' is already written: " +
						$"drop '{word.Value}'.",
					where);

				continue;
			}

			if (positional is not null)
				Report(
					ModifierOrder,
					$"Write the access first: '{word.Value} positional', " +
						$"not 'positional {word.Value}'.",
					where);

			said   = word.Value;
			access = word.Value switch
			{
				"internal" => PublishAccess.Internal,
				"private"  => PublishAccess.Private,
				_          => PublishAccess.Public,
			};
		}

		return ParsePublication(access ?? PublishAccess.Public, from, positional, positions);
	}

	/// <remarks>
	/// `with` is required before the rebindings here (§5.1), matching the other two
	/// extents an author already writes it for. The bare `Name (A = B)` form is still
	/// parsed underneath the check below rather than rejected at the grammar level —
	/// an author who never nests one namespace inside another might reasonably want
	/// the short form back, and if that turns out to be wanted, only the check needs
	/// to move or go, not the parsing it gates.
	/// </remarks>
	Decl ParseNamespace()
	{
		if (PastNesting())
		{
			var at = Current.Position;

			// The whole namespace, its header and its block.
			while (!AtEnd && !At(TokenKind.OpenBrace))
				Take();

			for (var open = 0; !AtEnd;)
			{
				var kind = Take().Kind;

				if (kind == TokenKind.OpenBrace)
					open++;
				else if (kind == TokenKind.CloseBrace && --open == 0)
					break;
			}

			return new Decl.Namespace("", [], [], []) { At = From(at) };
		}

		try
		{
			return ParseNamespaceWithin();
		}
		finally
		{
			_nesting--;
		}
	}

	Decl ParseNamespaceWithin()
	{
		var start = Current.Position;

		Take();                                     // `namespace`

		var name    = ExpectName("a namespace");
		var hasWith = TakeIfKeyword("with");

		if (!hasWith && At(TokenKind.OpenParen))
			Report(
				NamespaceNeedsWith,
				$"A namespace header's rebindings need 'with': write 'namespace {name} with " +
				"(A = B) { ... }' (§5.1).");

		var rebindings   = At(TokenKind.OpenParen) ? ParseRebindings() : [];
		var usings       = new List<Using>();

		// A rule the header's own expressions were lifted into is declared where the header is
		// written, beside this namespace: the header resolves against the enclosing scope, and
		// one put inside the block it introduces is a rule the header cannot see.
		var header = new List<Decl>(_lifted);

		_lifted.Clear();
		var declarations = new List<Decl>();

		Expect(TokenKind.OpenBrace);

		while (AtUsing())
			usings.Add(ParseUsing());

		while (!AtEnd && !At(TokenKind.CloseBrace))
		{
			var before      = _index;
			var declaration = ParseDeclaration();

			// Before the directive that lifted them, so the block reads in the order it
			// was written: what the expression became, and then its publication.
			declarations.AddRange(_lifted);
			_lifted.Clear();

			if (declaration is not null)
				declarations.Add(declaration);

			if (_index == before)
				SkipToDeclaration();
		}

		Expect(TokenKind.CloseBrace);

		_lifted.AddRange(header);

		return new Decl.Namespace(name, rebindings, usings, declarations) { At = From(start) };
	}

	List<Rebinding> ParseRebindings()
	{
		var rebindings = new List<Rebinding>();

		Expect(TokenKind.OpenParen);

		while (!AtEnd && !At(TokenKind.CloseParen))
		{
			// A name, qualified or not: `Std.Digit = HexDigit` means the rule that name resolves to,
			// as `Digit = HexDigit` does where `Digit` is in view.
			var start = Current.Position;
			var left  = ExpectQualifiedName();

			Expect(TokenKind.Equals);

			// The other reference position (§5.1): what replaces a rule may be any
			// operand, not only another rule's name. Lifted the same way a directive's
			// target is — into a rule declared where the `with` is written, so it reads
			// the trivia, the imports and the bindings that surround it.
			var rightAt = Current.Position;
			var right   = Substitute(left, ParseQuantifiedCore(rightAt), rightAt);

			rebindings.Add(new Rebinding(left, right, From(start)));

			if (!TakeIf(TokenKind.Comma))
				break;
		}

		Expect(TokenKind.CloseParen);

		return rebindings;
	}

	/// <summary>
	/// <c>parse Rule</c>, and everywhere else the notation refers to a rule: one operand,
	/// which may be any expression rather than only a name.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One operand, the same bound <c>recover</c>'s synchronization expression has (§8.2)
	/// — so a choice needs brackets, and the <c>with</c> that may follow is the
	/// directive's own rather than the operand's. Which keeps §5.1's two extents apart:
	/// a publication's <c>with</c> composes on top of an enclosing namespace's, and an
	/// expression's is applied before one, and only the parentheses say which was meant.
	/// </para>
	/// <para>
	/// Anything but a bare name is lifted into a rule of its own, declared right here,
	/// so everything after this reads a publication of a rule exactly as it always did.
	/// Its name is the <c>as</c> the directive had to give — a rule has to be called
	/// something, and the author naming the method has already chosen the word.
	/// </para>
	/// </remarks>
	/// <param name="positional">Where <c>positional</c> stands before the verb, or null.</param>
	/// <param name="modifiers">Where each word before the verb stands, for the editor.</param>
	Decl ParsePublication(
		PublishAccess access = PublishAccess.Public, int? from = null, int? positional = null,
		IReadOnlyList<int>? modifiers = null)
	{
		var start      = from ?? Current.Position;
		var word       = Take().Value!;
		var kind       = word == "parse" ? PublishKind.Parse : PublishKind.Find;
		var targetAt   = Current.Position;

		_directiveTarget = true;

		var target     = At(TokenKind.Identifier) && Next.Kind == TokenKind.Colon
			? ParseReference() : ParseQuantifiedCore(targetAt);

		_directiveTarget = false;

		var rebindings = TakeIfSuffixKeyword("with") ? ParseRebindings() : [];
		var alias      = TakeIfSuffixKeyword("as") ? ExpectName("an alias") : null;

		// The third part a rule has, in the place it reads as the method's own: `parse
		// … as Name : @T`. For a named rule it declares the public result contract;
		// for an inline expression it also tells the lifted rule what to construct.
		var type = TakeIf(TokenKind.Colon) ? ParseType() : null;
		var bufferedInput = TakeIfSuffixKeyword("stream");
		var bufferedBytes = bufferedInput && TakeIfSuffixKeyword("bytes");
		var yield = TakeIfSuffixKeyword("yield");
		var yieldType = yield && TakeIf(TokenKind.Colon) ? ParseType() : null;
		if (yield && type is not null && target is Expr.Reference(false, _, { Count: 0 }))
			Report(PublicationTypeOnRule, "Place the element type after 'yield', not before it.", type.At);

		// A `find` reads every position of the input already, and a `yield` has no `Try` form for
		// a position to be handed to: neither has the forms the word asks for.
		if (positional is { } positionalAt && (kind == PublishKind.Find || yield))
			Report(
				PositionalWithout,
				kind == PublishKind.Find
					? "A 'find' has no forms read from a position: it looks at every " +
						"position of the input itself. Drop 'positional'."
					: "A 'yield' has no forms read from a position: it has no 'Try' form " +
						"to begin where it is told. Drop 'positional'.",
				new Location(positionalAt, "positional".Length));

		var positions = modifiers ?? [];
		var asked     = positional is not null && kind == PublishKind.Parse && !yield;

		// A bare name is what this directive has always taken, and it still names the
		// rule it publishes — including the method name derived from it where no `as`
		// says otherwise.
		if (target is Expr.Reference(false, var named, { Count: 0 }))
		{
			return new Decl.Publish(kind, named, rebindings, alias) { At = From(start), Access = access, Positional = asked, PositionalAt = asked ? positional ?? -1 : -1, ModifierPositions = positions, BufferedInput = bufferedInput && !bufferedBytes, BufferedBytes = bufferedBytes, Yield = yield, ResultType = yieldType ?? type };
		}

		if (alias is null)
		{
			Report(
				PublicationNeedsName,
				$"'{word}' of anything but a rule's name needs 'as' to say what the method is " +
				"called: there is no name here to make one from.",
				new Location(targetAt, Current.Position - targetAt));

			return new Decl.Publish(kind, "", rebindings, null) { At = From(start), Access = access, Positional = asked, PositionalAt = asked ? positional ?? -1 : -1, ModifierPositions = positions, BufferedInput = bufferedInput && !bufferedBytes, BufferedBytes = bufferedBytes, Yield = yield, ResultType = yieldType };
		}

		_lifted.Add(new Decl.Rule(alias, [], type, target) { At = From(targetAt) });

		return new Decl.Publish(kind, alias, rebindings, alias) { At = From(start), Access = access, Positional = asked, PositionalAt = asked ? positional ?? -1 : -1, ModifierPositions = positions, BufferedInput = bufferedInput && !bufferedBytes, BufferedBytes = bufferedBytes, Yield = yield, ResultType = yieldType };
	}

	/// <summary>
	/// Rules made for an expression written where a rule's name goes, waiting to be put
	/// in the block being read — which only that block's own loop can do.
	/// </summary>
	readonly List<Decl> _lifted = [];

	int _substitutions;

	/// <summary>
	/// The name a rebinding's replacement is known by: its own, where it is one, and
	/// otherwise the name of a rule made for it here.
	/// </summary>
	/// <remarks>
	/// Named after what it replaces, the way a specialization is named after what it
	/// specializes — <c>Sep_With1</c> reads as "the Sep this <c>with</c> means". An
	/// author who happens to have written that name gets the ordinary duplicate-rule
	/// diagnostic, which is the same bargain every generated name in this compiler
	/// makes.
	/// </remarks>
	string Substitute(string left, Expr replacement, int at)
	{
		if (replacement is Expr.Reference(false, var named, { Count: 0 }))
			return named;

		// A qualified left side names the rule by its last part: a rule's name has no dot.
		var name = left.Substring(left.LastIndexOf('.') + 1) + "_With" + (++_substitutions).ToString(CultureInfo.InvariantCulture);

		_lifted.Add(new Decl.Rule(name, [], null, replacement) { At = From(at), Replaces = left });

		return name;
	}

	Decl ParseRule()
	{
		_panic    = false;
		_toldDeep = false;

		var start      = Current.Position;
		var name       = ExpectName("a rule");
		var givesBack  = TakeIf(TokenKind.Question);
		var parameters = At(TokenKind.OpenParen) ? ParseParameters() : [];
		var type       = TakeIf(TokenKind.Colon) ? ParseType() : null;
		var onFail     = ParseOnFail();

		Expect(TokenKind.Equals);

		var body = ParseBody();

		return new Decl.Rule(name, parameters, type, body)
		{
			At = From(start), GivesBack = givesBack, OnFail = onFail,
		};
	}

	/// <summary>
	/// <c>on fail "…"</c> after a rule's type and before its body — what a refusal of this
	/// rule says (§4, §7.5).
	/// </summary>
	/// <remarks>
	/// <c>on</c> and <c>fail</c> are ordinary words everywhere else, and reading them here
	/// takes nothing away: between a rule's type and its <c>=</c> nothing else may stand, so
	/// a word there is this clause or it is a mistake. The event is named so that what else
	/// a rule may want to say about itself can be written the same way.
	/// </remarks>
	string? ParseOnFail()
	{
		if (!AtKeyword("on"))
			return null;

		var at = Current.Position;

		Take();                                   // `on`

		if (!AtKeyword("fail"))
		{
			Report(
				ExpectedDeclaration,
				$"'{Current.Value ?? "this"}' is not something a rule can be told about itself; " +
				"'on fail \"…\"' is.",
				new Location(at, Current.Position - at));

			return null;
		}

		Take();                                   // `fail`

		if (!At(TokenKind.String))
		{
			Report(
				ExpectedDeclaration,
				"'on fail' says what a refusal of this rule says, which is a string: " +
				"on fail \"Expected an expression.\".",
				new Location(at, Current.Position - at));

			return null;
		}

		return Take().Value!;
	}

	List<Param> ParseParameters()
	{
		var parameters = new List<Param>();

		Expect(TokenKind.OpenParen);

		while (!AtEnd && !At(TokenKind.CloseParen))
		{
			var start = Current.Position;
			var name  = ExpectName("a parameter");
			var type  = TakeIf(TokenKind.Colon) ? ParseType() : null;

			parameters.Add(new Param(name, type, From(start)));

			if (!TakeIf(TokenKind.Comma))
				break;
		}

		Expect(TokenKind.CloseParen);

		return parameters;
	}

	/// <summary>The name a grammar's own state travels under (§7.7).</summary>
	Decl.Context ParseContext()
	{
		var start = _index;

		Take();                                   // `context`
		Expect(TokenKind.Colon);

		return new Decl.Context(ParseType()) { At = From(start) };
	}

	/// <summary>The one type every <c>with state</c> mark is written in (§7.8).</summary>
	Decl.State ParseState()
	{
		var start = _index;

		Take();                                   // `state`
		Expect(TokenKind.Colon);

		return new Decl.State(ParseType()) { At = From(start) };
	}

	/// <param name="withinHost">
	/// Whether this is an argument of a C# type, which is C# whether or not it was written
	/// with an <c>@</c> of its own — and so may be generic in turn.
	/// </param>
	TypeRef ParseType(bool withinHost = false)
	{
		if (PastNesting())
		{
			var at = Current.Position;

			// What is too deep is the rest of this argument: up to the comma or the close that ends it.
			for (var open = 0; !AtEnd; Take())
				if (At(TokenKind.Less))
					open++;
				else if (At(TokenKind.Greater) && open-- == 0 || At(TokenKind.Comma) && open == 0)
					break;

			return new TypeRef(true, "", false, From(at));
		}

		try
		{
			return ParseTypeWithin(withinHost);
		}
		finally
		{
			_nesting--;
		}
	}

	TypeRef ParseTypeWithin(bool withinHost)
	{
		var start     = Current.Position;
		var isHost    = TakeIf(TokenKind.At) || withinHost;
		var name      = ExpectQualifiedName();
		var arguments = new List<TypeRef>();
		var sequence  = false;

		// A C# type may be generic, and what stands between its brackets is C# as well:
		// `@KeyValuePair<string, Row>` names the type `Row`, not a rule. Only for a C# type,
		// since a rule and a parameter take no arguments. The arguments are spelled into the
		// name, which is what the generated file is written from.
		if (isHost && TakeIf(TokenKind.Less))
		{
			var spelled = new StringBuilder(name).Append('<');

			do
			{
				var argument = ParseType(withinHost: true);

				if (arguments.Count > 0)
					spelled.Append(", ");

				spelled.Append(argument.Name).Append(argument.IsOptional ? "?" : "").Append(argument.IsSequence ? "[]" : "");
				arguments.Add(argument);
			}
			while (TakeIf(TokenKind.Comma));

			Expect(TokenKind.Greater);

			name = spelled.Append('>').ToString();
		}

		// A value that may be absent, written as C# writes it, before the brackets of an array of such values (§4.1).
		var optional = TakeIf(TokenKind.Question);

		if (At(TokenKind.OpenBracket) && Next.Kind == TokenKind.CloseBracket)
		{
			Take();
			Take();

			sequence = true;
		}

		return new TypeRef(isHost, name, sequence, From(start)) { TypeArguments = arguments, IsOptional = optional };
	}

	// ── Expressions ──────────────────────────────────────────────────────────────

	Expr ParseBody()
	{
		if (PastNesting())
			return TooDeep();

		try
		{
			var start        = Current.Position;
			var alternatives = new List<Expr> { ParseAlternative() };

			while (!_panic && TakeIf(TokenKind.Bar))
				alternatives.Add(ParseAlternative());

			return alternatives.Count == 1
				? alternatives[0]
				: new Expr.Choice(alternatives) { At = From(start) };
		}
		finally
		{
			_nesting--;
		}
	}

	Expr ParseAlternative()
	{
		var start   = Current.Position;
		var pattern = ParseBound(ParseSequence(), start);

		if (!TakeIf(TokenKind.Arrow))
			return pattern;

		return new Expr.Construct(pattern, ParseValue()) { At = From(start) };
	}

	/// <summary>
	/// A binding power on an alternative — <c>&lt;&lt; 2</c> or <c>&gt;&gt; 3</c> (§4.3.1).
	/// </summary>
	/// <remarks>
	/// Two tokens rather than one, which costs nothing and keeps <c>&gt;&gt;</c> from
	/// having to be told apart from the end of a nested type argument list. Neither can
	/// appear where an alternative has just ended, so a doubled one here is unambiguous.
	/// </remarks>
	Expr ParseBound(Expr pattern, int start)
	{
		var isLeft = At(TokenKind.Less)    && Next.Kind == TokenKind.Less;
		var isDown = At(TokenKind.Greater) && Next.Kind == TokenKind.Greater;

		if (!isLeft && !isDown)
			return pattern;

		Take();
		Take();

		var number = Current.Kind == TokenKind.Integer;
		var level  = number && Current.Value is { } text && int.TryParse(text, out var parsed) ? parsed : -1;

		// At most MaxBindingPower: `<< n` reads its operand at n + 1, and the engine keeps that and
		// the ceiling a loop carries (§4.3.1) side by side in one int.
		if (level < 0 || level > MaxBindingPower)
		{
			Report(InvalidCount, $"A binding power is a whole number from 0 to {MaxBindingPower}: '<< 2', '>> 3'.");

			level = -1;
		}

		if (number)
			Take();

		return new Expr.Bound(pattern, isLeft, level) { At = From(start) };
	}

	Expr ParseSequence()
	{
		var start    = Current.Position;
		var operands = new List<Expr> { ParseElement() };

		while (!_panic && TakeIf(TokenKind.Ampersand))
			operands.Add(ParseElement());

		return operands.Count == 1
			? operands[0]
			: new Expr.Sequence(operands) { At = From(start) };
	}

	/// <summary>
	/// <c>a ~ b</c> — the same order as <c>&amp;</c> with nothing allowed between, and
	/// tighter, so <c>a &amp; b ~ c</c> is <c>a &amp; (b ~ c)</c>.
	/// </summary>
	Expr ParseGlued()
	{
		var start    = Current.Position;
		var operands = new List<Expr> { ParseOperand() };

		while (!_panic && TakeIf(TokenKind.Tilde))
			operands.Add(ParseOperand());

		return operands.Count == 1
			? operands[0]
			: new Expr.Glued(operands) { At = From(start) };
	}

	Expr ParseOperand()
	{
		if (!AtKeyword("when"))
			return ParseQuantified();

		var start = Current.Position;

		// `when:` reads as a capture, and here a capture cannot be called that: `when` opens a
		// guard. Said as what to do about it, and read on as the capture it was meant to be, so
		// that one name does not cost every message after it.
		if (Next.Kind == TokenKind.Colon)
		{
			Report(
				ExpectedExpression,
				"'when' begins a guard, so a capture cannot be called 'when'. Rename the capture — " +
				"'whenText:', say, or 'at:'.");

			Take();
			Take();                                 // `:`

			return new Expr.Capture("when", ParsePrefixed()) { At = From(start) };
		}

		Take();

		// `when (` and `when A is B` ask whether recognizers have strings in common, which
		// is a question about the grammar and is answered while the parser is built.
		// Anything else after `when` is C# and is asked while one runs. `is`, `not`, `and`
		// and `or` are contextual, like `when` itself: keywords only in this position.
		if (At(TokenKind.OpenParen) || StartsCondition())
			return new Expr.Condition(ParseAnyTest()) { At = From(start) };

		var value = ParseValue();

		// `on fail "…"` after the C#: what a refusal says where this guard said no (§7.5). `on` is
		// an ordinary word, and what may follow a guard is an operator or the end of the body, so
		// `on` followed by `fail` there is this clause and nothing else.
		if (!AtKeyword("on") || Next.Kind != TokenKind.Identifier || Next.Value != "fail")
			return new Expr.Guard(value) { At = From(start) };

		var onFailAt = Current.Position;
		var failEnd  = Next.Position + Next.Length;

		Take();                                   // `on`
		Take();                                   // `fail`

		if (!At(TokenKind.String))
		{
			Report(
				ExpectedExpression,
				"'on fail' after a guard says what a refusal says where the guard said no, which is a " +
				"string: when @(…) on fail \"Expected a valid date.\".",
				new Location(onFailAt, failEnd - onFailAt));

			return new Expr.Guard(value) { At = From(start) };
		}

		return new Expr.Guard(value) { At = From(start), OnFail = Take().Value!, OnFailAt = onFailAt };
	}

	/// <summary>Whether what follows `when` is a condition rather than a C# guard.</summary>
	/// <remarks>
	/// <para>
	/// One token of lookahead past the operand, which is what tells `when Version is "Old"`
	/// from `when @(qty > 0)`: only a condition has `is` after its first operand, and a C#
	/// guard is written with an `@` that a condition never has. The operand is read to be looked
	/// at and then read again for real, so whatever the first reading leaves is undone: what it
	/// reports would be said twice, and a rule it lifts out of a rebinding would be declared twice.
	/// </para>
	/// <para>
	/// <b>Asked once for each place.</b> The operand may hold another `when` — in a call's
	/// arguments, `when P(when Q(…))` — which is looked at when the outer one is and again when it
	/// is read for real; and so on down, so that every level doubled the reading of everything
	/// inside it: twenty-six levels took half a minute. The answer depends on nothing but where it
	/// is asked and how deep (MaxNesting), so it is kept, and each level is read a bounded number
	/// of times.
	/// </para>
	/// </remarks>
	bool StartsCondition()
	{
		var key = (_index, _nesting, _panic);

		if (_conditions.TryGetValue(key, out var known))
			return known;

		var at       = _index;
		var reported = _diagnostics.Count;
		var lifted   = _lifted.Count;
		var named    = _substitutions;
		var told     = _toldDeep;
		var found    = false;

		try
		{
			ParseValue();

			// A quantified left side is a condition said wrongly, and is told so where it is read.
			ReadPastQuantifierOfSide();

			found = AtSuffixKeyword("is") || AtSuffixKeyword("and") || AtSuffixKeyword("or");
		}
		catch (Exception)
		{
			found = false;
		}

		_diagnostics.RemoveRange(reported, _diagnostics.Count - reported);
		_lifted.RemoveRange(lifted, _lifted.Count - lifted);

		_substitutions = named;
		_toldDeep      = told;
		_index         = at;
		_panic         = false;

		return _conditions[key] = found;
	}

	/// <summary>What <see cref="StartsCondition"/> answered, by where it was asked.</summary>
	readonly Dictionary<(int Index, int Nesting, bool Panic), bool> _conditions = [];

	/// <summary>`or` between tests, which binds loosest.</summary>
	Test ParseAnyTest()
	{
		var tests = new List<Test> { ParseAllTest() };

		while (!_panic && AtSuffixKeyword("or"))
		{
			Take();

			tests.Add(ParseAllTest());
		}

		// A list and not a tree of pairs: a chain of a thousand is as deep as one of two.
		return tests.Count == 1 ? tests[0] : new Test.Any(tests);
	}

	/// <summary>`and` between tests, which binds tighter than `or` and looser than `is`.</summary>
	Test ParseAllTest()
	{
		var tests = new List<Test> { ParseOneTest() };

		while (!_panic && AtSuffixKeyword("and"))
		{
			Take();

			tests.Add(ParseOneTest());
		}

		return tests.Count == 1 ? tests[0] : new Test.All(tests);
	}

	/// <summary>One `A is B`, one `@(…)`, or a bracketed test.</summary>
	Test ParseOneTest()
	{
		if (At(TokenKind.OpenParen))
		{
			var start = Current.Position;

			if (PastNesting())
			{
				SkipNested();

				return new Test.Runs(new Expr.Reference(false, "", []) { At = From(start) });
			}

			try
			{
				Take();

				var inside = ParseAnyTest();

				Expect(TokenKind.CloseParen);

				return inside;
			}
			finally
			{
				_nesting--;
			}
		}

		var left = ParseValue(unmarkable: null);

		ReadPastQuantifierOfSide();

		// A C# guard among the conditions. It is a leaf and never a side of `is`: what `is`
		// asks is which strings two recognizers share, and a C# expression is neither.
		if (left is Expr.HostFragment)
		{
			if (!AtSuffixKeyword("is"))
				return new Test.Runs(left);

			Report(
				ExpectedIs,
				$"`is` asks whether two recognizers have a string in common, and a {HostLanguage} expression " +
				"is not one. A guard stands among the conditions on its own — " +
				"`when Version is \"Old\" and @(qty > 0)`.");

			Take();
			ParseValue();

			return new Test.Runs(left);
		}

		if (!AtSuffixKeyword("is"))
		{
			Report(
				ExpectedIs,
				"Expected `is`. A condition after `when` asks whether two recognizers have a string " +
				"in common, and both sides of that question are written out.");

			return new Test.Meets(left, left, false);
		}

		Take();

		var negated = AtKeyword("not");

		if (negated)
			Take();

		var right = ParseValue(unmarkable: null);

		ReadPastQuantifierOfSide();

		if (right is Expr.HostFragment)
			Report(
				ExpectedIs,
				$"The right side of `is` is a recognizer and not {HostLanguage}: the question is which strings " +
				"the two have in common.");

		return new Test.Meets(left, right, negated);
	}

	Expr ParseQuantified()
	{
		var start = Current.Position;

		return ParseWith(ParseQuantifiedCore(start), start);
	}

	Expr ParseQuantifiedCore(int start)
	{
		var operand = ParsePrefixed();

		Expr Quantify(
			QuantifierKind kind,
			int?           min       = null,
			string?        minName   = null,
			int?           max       = null,
			string?        maxName   = null,
			LengthOf?      minLength = null,
			LengthOf?      maxLength = null)
		{
			var quantified = new Expr.Quantified(operand, kind, min, minName, max, maxName)
			{
				At        = From(start),
				MinLength = minLength,
				MaxLength = maxLength,
			};

			ReadPastSecondQuantifier();

			return Recovering(quantified, start);
		}

		if (TakeIf(TokenKind.Question)) return Quantify(QuantifierKind.Optional);
		if (TakeIf(TokenKind.Star))     return Quantify(QuantifierKind.ZeroOrMore);
		if (TakeIf(TokenKind.Plus))     return Quantify(QuantifierKind.OneOrMore);

		if (!At(TokenKind.OpenBrace))
			return Recovering(operand, start);

		Take();

		var (min, minName, minLength) = ParseCount();

		int?      max       = min;
		string?   maxName   = minName;
		LengthOf? maxLength = minLength;

		if (TakeIf(TokenKind.Comma))
			(max, maxName, maxLength) = At(TokenKind.CloseBrace) ? (null, null, null) : ParseCount();

		var closeAt = Current.Position;

		Expect(TokenKind.CloseBrace);

		// Not caught later: a recognizer for {5,2} builds and runs, and simply never
		// matches, which is the hardest kind of grammar bug to see.
		if (min is { } lower && max is { } upper && lower > upper)
			Report(
				InvalidCount,
				$"'{{{lower},{upper}}}' asks for at least {lower} and at most {upper}, so it can never match.",
				new Location(start, closeAt + 1 - start));

		return Quantify(QuantifierKind.Count, min, minName, max, maxName, minLength, maxLength);
	}

	/// <summary>
	/// A quantifier on either side of <c>is</c>, said where it stands and read past.
	/// </summary>
	/// <remarks>
	/// A side of <c>is</c> is a value — a name, a literal, a set, a bracketed choice — which takes no
	/// quantifier. Left alone, the quantifier ended the rule and was told as a declaration the file
	/// does not have (GRAM2002).
	/// </remarks>
	void ReadPastQuantifierOfSide()
	{
		if (!At(TokenKind.Question) && !At(TokenKind.Star) && !At(TokenKind.Plus) && !AtCount())
			return;

		var at = Current.Position;

		while (At(TokenKind.Question) || At(TokenKind.Star) || At(TokenKind.Plus) || AtCount())
			if (Take().Kind == TokenKind.OpenBrace)
			{
				while (Current.Kind is TokenKind.Integer or TokenKind.Comma or TokenKind.Identifier or TokenKind.LengthName)
					Take();

				TakeIf(TokenKind.CloseBrace);
			}

		Report(
			QuantifiedSideOfIs,
			"A side of `is` is a name, a literal, a set or a bracketed choice, and takes no quantifier. " +
			"Name the repetition as a rule and ask about that: `Digits = ['0'..'9']+`, then " +
			"`when Version is Digits`.",
			From(at));
	}

	/// <summary>
	/// A quantifier after the one an operand already has — <c>'a'*?</c>, <c>'a'+*</c>, <c>'a'{2}?</c> —
	/// said where it stands and read past.
	/// </summary>
	/// <remarks>
	/// Nothing else can stand there: what follows an operand is a connector, a close or the end of the
	/// rule. Left alone, it ended the rule and was told as a declaration the file does not have.
	/// </remarks>
	void ReadPastSecondQuantifier()
	{
		while (At(TokenKind.Question) || At(TokenKind.Star) || At(TokenKind.Plus) || AtCount())
		{
			var at = Current.Position;

			if (Take().Kind == TokenKind.OpenBrace)
			{
				while (Current.Kind is TokenKind.Integer or TokenKind.Comma or TokenKind.Identifier or TokenKind.LengthName)
					Take();

				TakeIf(TokenKind.CloseBrace);
			}

			Report(
				SecondQuantifier,
				"An operand takes one quantifier, and a repetition is always greedy — there are no lazy " +
				"or possessive forms. To repeat a repetition, group it: ('a'*)?. To keep what a " +
				"repetition took from being given back, make it atomic: { 'a'* }.",
				From(at));
		}
	}

	/// <summary>
	/// Whether a <c>{</c> that opens a count stands here. One that opens an atomic group cannot follow an
	/// operand either, and is left to be told as the missing connector it is.
	/// </summary>
	bool AtCount()
	{
		if (!At(TokenKind.OpenBrace))
			return false;

		return Next.Kind is TokenKind.Integer or TokenKind.LengthName or TokenKind.Comma ||
			Next.Kind == TokenKind.Identifier && AfterNext.Kind is TokenKind.CloseBrace or TokenKind.Comma;
	}

	/// <summary>
	/// <c>Number with (Point = Comma)</c> — §5.1's substitution, applied to one
	/// expression instead of a whole <c>namespace</c> block. Checked last, outermost of
	/// quantifier/<c>recover</c>/<c>with</c> at this one precedence level: <c>Number+
	/// with (X=Y)</c> is <c>(Number+) with (X=Y)</c>, and the reverse needs parens.
	/// </summary>
	Expr ParseWith(Expr operand, int start)
	{
		// A loop rather than one of each: the two are different mechanisms on the same
		// operand and either may want the other around it, so what is written first is
		// innermost and the reader is not asked to remember an order.
		//
		// One token apart, and unambiguously: a rebinding is always parenthesized, so `(`
		// after `with` can only be one and the word `state` can only be the other. A rule
		// named `state` is still rebindable — that is written `with (state = other)`.
		//
		// Each one wraps the operand once more, so each is a level deeper (MaxNesting): a long
		// chain of them is a tree as deep as it is long, and every stage after this one walks it
		// by recursion.
		var levels = 0;

		try
		{
			while (TakeIfSuffixKeyword("with"))
			{
				if (PastNesting())
				{
					SkipNested();

					break;
				}

				levels++;

				operand = TakeIfKeyword("state")
					? new Expr.Marked(operand, ParseValue()) { At = From(start) }
					: new Expr.With(operand, ParseRebindings()) { At = From(start) };
			}

			return operand;
		}
		finally
		{
			_nesting -= levels;
		}
	}

	/// <summary>
	/// <c>recover eol</c>, or <c>recover eol =&gt; @Bad(…)</c> — a repetition that
	/// survives a bad element (§8.2).
	/// </summary>
	/// <remarks>
	/// The synchronization expression is a prefixed operand rather than a whole sequence:
	/// anything larger would swallow the <c>&amp;</c> that ends the repetition's place in
	/// the sequence it sits in.
	/// </remarks>
	Expr Recovering(Expr repetition, int start)
	{
		if (!TakeIfSuffixKeyword("recover"))
			return repetition;

		var sync    = ParsePrefixed();
		var factory = TakeIf(TokenKind.Arrow) ? ParseValue() : null;

		return new Expr.Recovering(repetition, sync, factory) { At = From(start) };
	}

	/// <summary>A number where a value goes, with the same overflow care as a count.</summary>
	Expr ParseNumber()
	{
		var token = Take();

		if (int.TryParse(token.Value!, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
			return new Expr.Number(value) { At = new Location(token.Position, token.Length) };

		Report(
			InvalidCount,
			$"'{token.Value}' is too large for an argument.",
			new Location(token.Position, token.Length));

		return new Expr.Number(0) { At = new Location(token.Position, token.Length) };
	}

	/// <summary>
	/// One side of a count: a number, a value parameter's name, or <c>#q</c>, the length of
	/// a bound text.
	/// </summary>
	(int? Value, string? Name, LengthOf? Length) ParseCount()
	{
		if (At(TokenKind.Identifier))
		{
			RefuseReservedOperand(Current);

			return (null, Take().Value, null);
		}

		if (At(TokenKind.LengthName))
		{
			RefuseReservedName(Current, "a binding");

			var length = Take();

			return (null, null, new LengthOf(length.Value!, new Location(length.Position, length.Length)));
		}

		if (!At(TokenKind.Integer))
		{
			Report(InvalidCount, "Expected a repetition count, a parameter name or a length such as #q.");

			return (null, null, null);
		}

		var token = Take();

		// int.Parse would throw, and an exception out of here is not a grammar error any
		// more — it is a generator crash, reported against the consumer's build as
		// CS8785 with our stack trace in it.
		if (!int.TryParse(token.Value!, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
		{
			Report(
				InvalidCount,
				$"'{token.Value}' is too large for a repetition count.",
				new Location(token.Position, token.Length));

			return (null, null, null);
		}

		return (count, null, null);
	}

	/// <remarks>
	/// Every operand is read through here, a group's contents one level further in than the
	/// group, so this is where its depth is counted (<see cref="MaxNesting"/>).
	/// </remarks>
	Expr ParsePrefixed()
	{
		if (PastNesting())
			return TooDeep();

		try
		{
			if (!At(TokenKind.PositiveLookahead) && !At(TokenKind.NegativeLookahead))
				return ParseCaptured();

			var start      = Current.Position;
			var isPositive = Take().Kind == TokenKind.PositiveLookahead;

			return new Expr.Lookahead(isPositive, ParseCaptured()) { At = From(start) };
		}
		finally
		{
			_nesting--;
		}
	}

	/// <summary>
	/// An operand past <see cref="MaxNesting"/>: said once, where it begins (<see cref="PastNesting"/>),
	/// and read past without being looked into.
	/// </summary>
	/// <remarks>
	/// What is read past is the operand and everything nested in it, up to where the operand
	/// it stands in goes on: the close that balances an open of its own, or a connector, a
	/// close or the end of the rule at its own level. The rule is broken, so what the later
	/// stages would say about it is dropped (GramCompiler), and the operands it stands in
	/// close as they were written, with no message for each of them; nor is the reading of
	/// the rule abandoned, so what stands after the operand is read as written.
	/// </remarks>
	Expr TooDeep()
	{
		var start = Current.Position;

		SkipNested();

		return new Expr.Reference(false, "", []) { At = From(start) };
	}

	/// <summary>
	/// Whether one level further in is past <see cref="MaxNesting"/>: if it is, it is said here, where
	/// it begins, and the caller reads past it; if not, the level is entered, and the caller leaves it
	/// in a <c>finally</c>.
	/// </summary>
	bool PastNesting()
	{
		if (_nesting < MaxNesting)
		{
			_nesting++;

			return false;
		}

		// Once a rule: what is read past is read past, and the levels it left are not each told.
		if (_toldDeep)
			return true;

		_toldDeep = true;

		Report(
			NestedTooDeep,
			$"This stands more than {MaxNesting} levels deep inside groups, conditions, types or namespaces, " +
			"past what the generator reads. Name the inner part as a rule of its own and call it.");

		return true;
	}

	/// <summary>
	/// Reads past what is too deep: up to where what it stands in goes on — the close that balances
	/// an open of its own, or a connector, a close or a new rule at its own level.
	/// </summary>
	void SkipNested()
	{
		var open = 0;

		while (!At(TokenKind.EndOfFile))
		{
			var kind = Current.Kind;

			if (kind is TokenKind.OpenParen or TokenKind.OpenBrace or TokenKind.OpenBracket)
				open++;
			else if (kind is TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.CloseBracket)
			{
				if (open == 0)
					break;

				open--;
			}
			else if (open == 0 && kind is TokenKind.Ampersand or TokenKind.Bar or TokenKind.Tilde)
				break;
			else if (open == 0 && StartsDeclaration())
				break;

			Take();
		}
	}

	Expr ParseCaptured()
	{
		// `$q:` binds at a capture's level, and for the same reason a capture is read here:
		// `$q: '"'{3,}` is `($q: '"'){3,}`, and the count belongs to what is bound.
		if (At(TokenKind.BindingName) && Next.Kind == TokenKind.Colon)
		{
			var at    = Current.Position;

			RefuseReservedName(Current, "a binding");

			var bound = Take().Value!;

			Take();                                 // `:`

			return new Expr.Bind(bound, ParsePrefixed()) { At = From(at) };
		}

		if (!At(TokenKind.Identifier) || Next.Kind != TokenKind.Colon)
			return ParsePrimary();

		var start = Current.Position;

		RefuseReservedName(Current, "a capture");

		var name  = Take().Value!;

		Take();                                     // `:`

		// Prefixed and not primary: §3.6 writes `n: ?=Number`, a capture of what a
		// lookahead saw. The two nest either way round — `?=n: Number` is the same
		// question asked with the naming inside — and only one of them used to parse.
		return new Expr.Capture(name, ParsePrefixed()) { At = From(start) };
	}

	Expr ParsePrimary()
	{
		if (AtKeyword("switch") && Next.Kind is TokenKind.At or TokenKind.HostExpression)
			return ParseSwitch();

		var start = Current.Position;

		// `'a'..'z'` is a range only between brackets, where a set of them may stand. Out here it
		// would end the rule at the `..`, and be told as a declaration the file does not have: said
		// where it is, and read as the set that was meant.
		if (At(TokenKind.Character) && Next.Kind == TokenKind.DotDot)
		{
			var from = Take().Value!;
			var dots = Take();
			var to   = ParseUpperBound(dots);

			Report(
				MalformedRange,
				"A range stands between brackets, as an element of a set: ['a'..'z'].",
				From(start));

			return new Expr.ElementSet(false, [new Elem.Chars(from, to) { At = From(start) }]) { At = From(start) };
		}

		switch (Current.Kind)
		{
			case TokenKind.Character:
			case TokenKind.String:
			case TokenKind.CaseInsensitiveCharacter:
			case TokenKind.CaseInsensitiveString:
			{
				var token      = Take();
				var isChar     = token.Kind is TokenKind.Character or TokenKind.CaseInsensitiveCharacter;
				var ignoreCase = token.Kind is TokenKind.CaseInsensitiveCharacter or TokenKind.CaseInsensitiveString;

				return new Expr.Literal(isChar, token.Value!) { At = From(start), IgnoreCase = ignoreCase };
			}

			case TokenKind.HostExpression:
				return new Expr.HostFragment(Take().Value!) { At = From(start) };

			case TokenKind.OpenBracket:
				return ParseElementSet();

			case TokenKind.OpenParen:
			{
				Take();

				// Inside the brackets of a directive's target is an ordinary body, where `use` opens a binding as it
				// does anywhere: only the target's own first word may be a rule named `use`.
				var target = _directiveTarget;

				_directiveTarget = false;

				var body = ParseBody();

				_directiveTarget = target;

				Expect(TokenKind.CloseParen);

				return new Expr.Group(body) { At = From(start) };
			}

			case TokenKind.OpenBrace:
			{
				Take();

				var body = ParseBody();

				Expect(TokenKind.CloseBrace);

				return new Expr.Atomic(body) { At = From(start) };
			}

			// A block binding opened where an operand goes is told so (GramParser.LineBlocks.cs), and read
			// as if it had been bracketed. Not in a directive's target, which is never a binding and after
			// which `use` may be followed by words of the directive's own: `parse use stream`.
			case TokenKind.Identifier when _lineBlocks && !_directiveTarget && AtBlockBinding():
				return ParseBindingAsOperand();

			case TokenKind.At:
			case TokenKind.Identifier:
				return ParseReferenceOrCall(unmarkable: null);

			case TokenKind.BindingName:
				RefuseReservedName(Current, "a binding");

				return new Expr.Same(Take().Value!) { At = From(start) };

			// Reported and read past, not left to the generic message: what was meant is
			// clear, and the fix is to write it where a count goes.
			case TokenKind.LengthName:
			{
				RefuseReservedName(Current, "a binding");

				var length = Take();

				Report(
					LengthOutsideCount,
					$"A length '#{length.Value}' stands only inside count braces, as in X{{#{length.Value}}}; " +
					$"to match the bound text itself, write '${length.Value}'.",
					new Location(length.Position, length.Length));

				return new Expr.Same(length.Value!) { At = From(start) };
			}

			default:
				Report(ExpectedExpression, "Expected a literal, a reference, an element set, a group or an atomic group.");

				_panic = true;

				return new Expr.Reference(false, "", []) { At = From(start) };
		}
	}

	/// <summary>
	/// <c>switch @(…) { case 0: … case "s": … default: … }</c> — one case taken by a value C# computes
	/// (§3.6).
	/// </summary>
	/// <remarks>
	/// Read to the closing brace whatever goes wrong inside, so that a broken switch costs its own
	/// messages and not the rule after it. Each label is kept in the spelling the generated
	/// <c>switch</c> writes it in: a number as C# reads it, a string escaped.
	/// </remarks>
	Expr ParseSwitch()
	{
		var start = Take().Position;            // `switch`
		var value = ParseValue();

		Expect(TokenKind.OpenBrace);

		var cases   = new List<Expr.SwitchCase>();
		var labels  = new HashSet<string>(StringComparer.Ordinal);
		var pending = new List<string?>();

		var numbers = false;
		var strings = false;
		var broken  = false;

		_switches++;

		while (!_panic && !At(TokenKind.CloseBrace) && !AtEnd)
		{
			var labelAt = Current.Position;

			if (!AtKeyword("case") && !AtKeyword("default"))
			{
				Report(
					SwitchLabelExpected,
					"A switch's braces hold 'case' labels and a 'default', each followed by ':' and a body: " +
					"'case 0: Text'.");

				broken = true;

				break;
			}

			var isDefault = Take().Value == "default";
			var label     = isDefault ? null : ParseSwitchLabel();

			if (label is null && !isDefault)
			{
				broken = true;

				break;
			}

			if (label is not null)
			{
				var isString = label.StartsWith("\"", StringComparison.Ordinal);

				numbers |= !isString;
				strings |= isString;
			}

			if (!labels.Add(label ?? "default"))
				Report(
					SwitchLabelTwice,
					isDefault
						? "A switch has one 'default'."
						: $"The label {label} is written twice in this switch: each value selects one body.",
					From(labelAt));

			Expect(TokenKind.Colon);

			pending.Add(label);

			// Several labels may share one body; each label still selects one path.
			if (AtKeyword("case") || AtKeyword("default"))
				continue;

			if (At(TokenKind.CloseBrace) || AtEnd)
			{
				Report(
					SwitchEmpty,
					"A label needs a body after its ':' — the grammar its value selects: 'case 0: Text'. " +
					"Write 'none' for a case that matches nothing.",
					From(labelAt));

				break;
			}

			var body = ParseBody();

			foreach (var item in pending)
				cases.Add(new Expr.SwitchCase(item, body));

			pending.Clear();

			TakeIf(TokenKind.Semicolon);
		}

		_switches--;

		// What stands after a label the switch cannot read is read past, to the brace that closes the
		// switch, so that it costs one message and the rule goes on after it.
		if (broken)
			SkipToClose();

		Expect(TokenKind.CloseBrace);

		if (labels.Count == 0 && !broken && !_panic)
			Report(
				SwitchEmpty,
				"A switch needs at least one 'case' or a 'default': 'switch @(kind) { case 0: Text default: none }'.",
				new Location(start, Math.Max(1, From(start).Length)));

		if (numbers && strings)
			Report(
				SwitchLabelsMixed,
				"A switch's labels are all whole numbers or all strings, since the value they are compared " +
				"with has one type.",
				new Location(start, Math.Max(1, From(start).Length)));

		return new Expr.Switch(value, cases) { At = From(start) };
	}

	/// <summary>
	/// A label after <c>case</c>, in the spelling C# writes it in, or null where there is none, which is
	/// said here.
	/// </summary>
	string? ParseSwitchLabel()
	{
		var at       = Current.Position;
		var negative = TakeIf(TokenKind.Minus);

		if (At(TokenKind.Integer))
		{
			var text = (negative ? "-" : "") + Take().Value;

			if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var signed))
				return signed.ToString(CultureInfo.InvariantCulture);

			if (!negative && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var unsigned))
				return unsigned.ToString(CultureInfo.InvariantCulture) + "UL";

			Report(
				SwitchLabelExpected,
				$"The label {text} is too large: a numeric label fits a long or, if not negative, a ulong.",
				From(at));

			return "0";
		}

		if (!negative && At(TokenKind.String))
		{
			var text = Take().Value!
				.Replace("\\", "\\\\")
				.Replace("\"", "\\\"")
				.Replace("\r", "\\r")
				.Replace("\n", "\\n")
				.Replace("\t", "\\t")
				.Replace("\0", "\\0");

			return "\"" + text + "\"";
		}

		Report(
			SwitchLabelExpected,
			"A 'case' label is a whole number or a string: 'case 0:', 'case -1:', 'case \"text\":'.");

		return null;
	}

	/// <summary>
	/// Reads up to the close of what is open here — a brace, a bracket or a parenthesis that balances
	/// no open of its own — or to a declaration, where a close was never written.
	/// </summary>
	void SkipToClose()
	{
		var open = 0;

		while (!AtEnd)
		{
			var kind = Current.Kind;

			if (kind is TokenKind.OpenBrace or TokenKind.OpenParen or TokenKind.OpenBracket)
				open++;
			else if (kind is TokenKind.CloseBrace or TokenKind.CloseParen or TokenKind.CloseBracket)
			{
				if (open == 0)
					return;

				open--;
			}
			else if (open == 0 && StartsDeclaration())
				return;

			Take();
		}
	}

	/// <summary>A value position — <c>=&gt;</c> and <c>when</c> take these.</summary>
	/// <param name="unmarkable">
	/// Why a read-length mark cannot stand here, said where one does; null where one may, as on a side of
	/// <c>is</c>, which is a recognizer.
	/// </param>
	Expr ParseValue(string? unmarkable = MarkOnValue)
	{
		return At(TokenKind.At) || At(TokenKind.Identifier) ? ParseReferenceOrCall(unmarkable) : ParsePrimary();
	}

	Expr ParseReferenceOrCall(string? unmarkable = MarkOnValue)
	{
		var start     = Current.Position;
		var reference = ParseReference(unmarkable);

		if (!At(TokenKind.OpenParen))
			return reference;

		// The arguments are a level further in, as a group's contents are.
		if (PastNesting())
		{
			SkipNested();

			return reference;
		}

		try
		{
			Take();

			var arguments = new List<Expr>();

			while (!AtEnd && !At(TokenKind.CloseParen))
			{
				// §4.2: an argument is a piece of grammar or a value. A number is only ever the
				// second — there is no position in a recognition expression where a bare one
				// means anything — so it is read here and nowhere else.
				arguments.Add(At(TokenKind.Integer) ? ParseNumber() : ParseAlternative());

				if (!TakeIf(TokenKind.Comma))
					break;
			}

			Expect(TokenKind.CloseParen);

			return new Expr.Call(reference, arguments) { At = From(start) };
		}
		finally
		{
			_nesting--;
		}
	}

	/// <param name="unmarkable">
	/// Why a read-length mark cannot stand here, said where one does (<see cref="ReadLengthMark"/>); null where a
	/// recognizer of the host is read and one may.
	/// </param>
	Expr.Reference ParseReference(string? unmarkable = MarkOnValue)
	{
		var start         = Current.Position;
		var isHost        = TakeIf(TokenKind.At);

		// `@{Op:+}`: braces after `@` hold a hook and its read length, and nothing else (§2).
		if (isHost && At(TokenKind.OpenBrace))
			return ParseBracedMark(start, unmarkable);

		if (!isHost && Next.Kind != TokenKind.Dot && At(TokenKind.Identifier))
			RefuseReservedOperand(Current);

		var name          = ExpectQualifiedName();
		var typeArguments = new List<TypeRef>();

		// `<<` is a binding power (§4.3.1) and never the start of a type argument list:
		// nothing may follow the first `<` but a type, and a type never begins with `<`.
		if (Next.Kind != TokenKind.Less && At(TokenKind.Less))
		{
			var open = Take().Position;

			do
				typeArguments.Add(ParseType());
			while (TakeIf(TokenKind.Comma));

			Expect(TokenKind.Greater);

			// A rule, a parameter or a capture takes no type arguments, and they used to be read
			// and dropped without a word: only a C# name is generic.
			if (!isHost)
			{
				Report(
					TypeArgumentsOnGrammarName,
					$"'{name}' is a name of the grammar — a rule, a parameter or a capture — and takes no type " +
					$"arguments. Only a {HostLanguage} name is generic, and it is written with '@': '@{name}<…>'.",
					From(open));

				typeArguments.Clear();
			}
		}

		var reference = new Expr.Reference(isHost, name, typeArguments) { At = From(start) };

		if (!isHost || !AtMark())
			return reference;

		var least = ParseMark(name, braced: false);

		// A quantifier glued to a mark would read as more of the mark — `@Op:++`, `@Op:+*` — so a marked hook that is
		// repeated is braced, and the quantifier stands outside, as it does after any operand.
		if (At(TokenKind.Question) || At(TokenKind.Star) || At(TokenKind.Plus) || AtCount())
		{
			var quantifier = At(TokenKind.OpenBrace) ? "{n}" : Current.Kind.Spelling();

			Report(
				ReadLengthMark,
				$"A marked hook that is repeated is written in braces, the quantifier outside them: " +
				$"'@{{{name}:+}}{quantifier}'. Glued to the mark, the quantifier would read as more of the mark.",
				new Location(Current.Position, Math.Max(Current.Length, 1)));
		}

		return Unmarkable(reference with { At = From(start), Least = least }, start, unmarkable);
	}

	/// <summary>What is said of a mark where a value goes: a value reads nothing, so it has no length to mark.</summary>
	const string MarkOnValue =
		"A read length marks a recognizer of the host, and this is a value, which reads nothing: leave the mark out.";

	/// <summary>What is said of a mark in an element set, whose test reads one item whenever it holds.</summary>
	const string MarkOnElement =
		"A recognizer in an element set tests one item, which it always reads: leave the mark out.";

	/// <summary>
	/// Whether a read-length mark follows a recognizer of the host: a colon glued to one of the glyphs a mark may
	/// begin with. Nothing else has a colon there followed by these — a publication's <c>parse @X : @T</c> has a type
	/// after it, and a type never begins so — so the publication form keeps its colon.
	/// </summary>
	bool AtMark()
	{
		return At(TokenKind.Colon) && Next.Kind is TokenKind.Plus or TokenKind.Star or TokenKind.Question or TokenKind.OpenBrace;
	}

	/// <summary>
	/// The mark after the colon of <c>@Op:+</c>, read from the colon on: the fewest items the hook reads on a success.
	/// <c>+</c> is a read length; <c>*</c>, the default said aloud, is one only in braces (<c>@{Op:*}</c>), where it
	/// cannot be a repetition slipped in by a stray colon. The rest are said where they stand and read as no mark.
	/// </summary>
	int ParseMark(string name, bool braced)
	{
		var at = Current.Position;

		Take();                                     // `:`

		if (TakeIf(TokenKind.Plus))
			return 1;

		if (TakeIf(TokenKind.Star))
		{
			if (braced)
				return 0;

			Report(
				ReadLengthMark,
				$"'@{name}:*' says what '@{name}' says already, that the hook may read nothing: leave the mark out, or " +
				$"say it in braces, '@{{{name}:*}}'. A repetition is '@{name}*'.",
				From(at));

			return 0;
		}

		if (At(TokenKind.OpenBrace))
		{
			Take();

			while (Current.Kind is TokenKind.Integer or TokenKind.Comma or TokenKind.Identifier or TokenKind.LengthName)
				Take();

			TakeIf(TokenKind.CloseBrace);

			Report(
				ReadLengthMark,
				$"A read length is '+' only: '@{name}:+' reads at least one item on every success. An exact length is " +
				$"not a mark yet; a repetition is '@{name}{{n}}'.",
				From(at));

			return 0;
		}

		Take();                                     // `?`

		Report(
			ReadLengthMark,
			$"A read length is '+' only: '@{name}:+' reads at least one item on every success. An optional hook is " +
			$"'@{name}?'.",
			From(at));

		return 0;
	}

	/// <summary>
	/// <c>@{Op:+}</c> or <c>@{Op:*}</c>, read from the brace on: the one place braces follow <c>@</c>. Razor's block of C# is not
	/// written in a grammar (§2), so anything else in them is said as that.
	/// </summary>
	Expr.Reference ParseBracedMark(int start, string? unmarkable)
	{
		Take();                                     // `{`

		if (!At(TokenKind.Identifier) ||
			Next.Kind is not (TokenKind.Colon or TokenKind.Dot or TokenKind.Less or TokenKind.CloseBrace))
		{
			Report(
				ReadLengthMark,
				$"Braces after '@' hold a hook and its read length, '@{{Op:+}}', and nothing else: a block of {HostLanguage} is not " +
				$"written in a grammar (docs/syntax.md §2). Write the {HostLanguage} in the class the grammar is attached to and " +
				"call it, or write a value as '@(…)'.",
				From(start));

			var open = 1;

			while (!AtEnd && open > 0)
			{
				if (At(TokenKind.OpenBrace))
					open++;
				else if (At(TokenKind.CloseBrace))
					open--;

				Take();
			}

			return new Expr.Reference(true, "", []) { At = From(start) };
		}

		var name          = ExpectQualifiedName();
		var typeArguments = new List<TypeRef>();

		if (TakeIf(TokenKind.Less))
		{
			do
				typeArguments.Add(ParseType());
			while (TakeIf(TokenKind.Comma));

			Expect(TokenKind.Greater);
		}

		var marked = AtMark();
		var least  = marked ? ParseMark(name, braced: true) : 0;

		Expect(TokenKind.CloseBrace);

		// Braces always hold a mark, so that '@{Op:*}' is never a slip for something else.
		if (!marked)
			Report(
				ReadLengthMark,
				$"Braces after '@' hold a hook and its read length: '@{{{name}:+}}' (reads something on every success) or " +
				$"'@{{{name}:*}}' (may read nothing). Without a mark the hook is written '@{name}'.",
				From(start));

		return Unmarkable(new Expr.Reference(true, name, typeArguments) { At = From(start), Least = least }, start, unmarkable);
	}

	/// <summary>A marked reference where a mark cannot stand: said, and read without the mark.</summary>
	Expr.Reference Unmarkable(Expr.Reference reference, int start, string? unmarkable)
	{
		if (unmarkable is null || reference.Least == 0)
			return reference;

		Report(ReadLengthMark, unmarkable, From(start));

		return reference with { Least = 0 };
	}

	Expr ParseElementSet()
	{
		var start = Current.Position;

		Expect(TokenKind.OpenBracket);

		var negated = TakeIf(TokenKind.Caret);
		var items   = new List<Elem>();

		do
		{
			var itemStart = Current.Position;

			switch (Current.Kind)
			{
				case TokenKind.Character:
				case TokenKind.CaseInsensitiveCharacter:
				{
					var from = Take();

					if (from.Kind == TokenKind.CaseInsensitiveCharacter)
						ReportCaseInsensitiveElement(from);

					var to = At(TokenKind.DotDot) ? ParseUpperBound(Take()) : null;

					// Kept as written in the tree a refused grammar leaves, so that the items after it
					// are read as they stand.
					items.Add(new Elem.Chars(from.Value!, to) { At = From(itemStart) });

					break;
				}

				case TokenKind.UnicodeCategory:
					items.Add(new Elem.Category(Take().Value!) { At = From(itemStart) });
					break;

				case TokenKind.At:
				case TokenKind.Identifier:
					items.Add(new Elem.Ref(ParseReference(MarkOnElement)) { At = From(itemStart) });
					break;

				default:
					Report(ExpectedExpression, "Expected a character, a range, a Unicode category or a reference.");
					goto done;
			}
		}
		while (TakeIf(TokenKind.Bar));

	done:
		Expect(TokenKind.CloseBracket);

		return new Expr.ElementSet(negated, items) { At = From(start) };
	}

	/// <summary>
	/// The character after a range's <c>..</c>, or null where none stands there, which is said here: it
	/// used to read as the range's first character alone, so that <c>['a'..]</c> was <c>['a']</c>.
	/// </summary>
	string? ParseUpperBound(Token dots)
	{
		if (At(TokenKind.Character))
			return Take().Value;

		if (At(TokenKind.CaseInsensitiveCharacter))
		{
			var bound = Take();

			ReportCaseInsensitiveElement(bound);

			return bound.Value;
		}

		if (At(TokenKind.String) || At(TokenKind.CaseInsensitiveString))
		{
			var bound = Take();

			Report(
				MalformedRange,
				"A range's bounds are characters, in single quotes: ['a'..'z'].",
				new Location(bound.Position, bound.Length));

			return null;
		}

		Report(
			MalformedRange,
			"A range needs a character after '..': ['a'..'z']. A set of one character is written ['a'].",
			new Location(dots.Position, dots.Length));

		return null;
	}

	void ReportCaseInsensitiveElement(Token token)
	{
		Report(
			CaseInsensitiveElement,
			"A set holds characters as they are written, so a case-insensitive one cannot be its element or " +
			"a range's bound: write both cases, ['a'..'z' | 'A'..'Z'], or a choice of literals, 'a'i | 'b'i.",
			new Location(token.Position + token.Length - 1, 1));
	}

	// ── Recovery ─────────────────────────────────────────────────────────────────

	/// <summary>
	/// Skips to something that can begin a declaration, so a broken rule costs one
	/// diagnostic instead of every diagnostic after it.
	/// </summary>
	void SkipToDeclaration()
	{
		Take();

		while (!AtEnd && !At(TokenKind.CloseBrace))
		{
			if (StartsDeclaration())
				return;

			Take();
		}
	}

	/// <summary>
	/// Whether a declaration begins here — a rule, a `using`, a namespace, a publication with or
	/// without its access — where reading past a broken one may stop.
	/// </summary>
	bool StartsDeclaration()
	{
		// `context : @T` and `state : @T` name a host type; `state: B` without the `@` is a binding
		// inside a broken rule, which recovery has to step over rather than stop at.
		return StartsRule() || AtUsing() || AtKeyword("namespace") || AtPublication() ||
			AtModifiers() ||
			(AtKeyword("context") || AtKeyword("state")) && Next.Kind == TokenKind.Colon && AfterNext.Kind == TokenKind.At;
	}
}

/// <summary>What parsing produced: a tree, and everything wrong with the source.</summary>
sealed class ParseResult(GrammarFile file, IReadOnlyList<GramDiagnostic> diagnostics)
{
	public GrammarFile                   File        { get; } = file;
	public IReadOnlyList<GramDiagnostic> Diagnostics { get; } = diagnostics;

	/// <inheritdoc cref="TokenList.Pragmas"/>
	public IReadOnlyList<GramPragma> Pragmas { get; init; } = [];

	public bool HasErrors => Diagnostics.Count > 0;

	/// <summary>The tree, then the diagnostics — both in one comparable dump.</summary>
	public override string ToString()
	{
		var text = new StringBuilder(File.ToString());

		foreach (var diagnostic in Diagnostics)
			text.EndLine().Append(diagnostic);

		return text.ToString();
	}
}
