using System;
using System.Collections.Generic;

namespace DotGram.Grammar.Parsing;

/// <summary>
/// Block bindings, <c>use X as prefix</c>, <c>use X as indent</c>, <c>use X as (P)</c>, each with an optional
/// <c>in Body</c>: read only where line blocks are (<see cref="GrammarOptions.LineBlocks"/>,
/// <c>docs/internal/design/line-blocks.md</c> §2 and §3).
/// </summary>
/// <remarks>
/// <para>
/// A file of its own while the feature is internal. The words <c>use</c>, <c>in</c>, <c>prefix</c> and
/// <c>indent</c> are read here and nowhere in <c>GramParser.cs</c>, whose words the editor's vocabulary
/// and the language reference are held to by their tests; an unfinished feature is offered by neither.
/// Once line blocks are published, this moves into that file and the words join the vocabulary.
/// </para>
/// <para>
/// With line blocks off nothing here is asked: every entry point is behind <c>_lineBlocks</c>.
/// </para>
/// </remarks>
sealed partial class GramParser
{
	/// <summary>
	/// Whether a directive's target is being read, where a binding never stands and <c>use</c> may be a
	/// rule's name followed by the directive's own words: <c>parse use stream</c>, <c>parse use(a) as U</c>.
	/// </summary>
	bool _directiveTarget;

	/// <summary>
	/// How many <c>switch</c> bodies the parser is inside, where a case's body may end with no <c>;</c>
	/// and the next word may be <c>case</c> or <c>default</c>: <c>case 0: use case 1: …</c>.
	/// </summary>
	int _switches;

	/// <summary>An element of a sequence: a block binding where line blocks are read and one opens here, or a glued operand.</summary>
	Expr ParseElement()
	{
		return _lineBlocks && AtBlockBinding() ? ParseBinding() : ParseGlued();
	}

	/// <summary>Whether a block binding opens here rather than a rule called <c>use</c> being named.</summary>
	/// <remarks>
	/// <para>
	/// Asked the way <see cref="AtPublication"/> asks it of <c>parse</c> and <c>find</c>: by what follows the
	/// word, never by the word alone, so that <c>use</c> stays a name wherever it is one today. What is taken
	/// for a binding here is a syntax error without line blocks — an operand after an operand needs a
	/// connector — so no grammar that compiles changes its meaning.
	/// </para>
	/// <para>
	/// So <c>use</c> stays a name where it heads a rule or any other declaration, and where the token after
	/// it does: a body that ends in <c>&amp; use</c> keeps the next line's rule, <c>parse</c> or <c>find</c>.
	/// It stays a name before <c>:</c> (a capture named <c>use</c>), before <c>with</c>, <c>recover</c> and
	/// <c>as</c> (which go on with a reference today), before anything that cannot begin an operand, and in a
	/// <c>switch</c> before <c>case</c> and <c>default</c>, which begin the next label there. Before
	/// <c>(</c> and <c>{</c> it is a call or a count of the rule (<c>use(a)</c>, <c>use{2}</c>) unless an
	/// <c>as</c> follows the bracket's match, found by a scan bounded as <see cref="StartsParameterizedRule"/>
	/// bounds its own.
	/// </para>
	/// </remarks>
	bool AtBlockBinding()
	{
		if (!AtKeyword("use") || StartsDeclaration())
			return false;

		var at = _index;

		_index++;

		var declares = StartsDeclaration();

		_index = at;

		if (declares)
			return false;

		switch (Next.Kind)
		{
			case TokenKind.Identifier:
				return Next.Value is not ("with" or "recover" or "as") &&
					!(_switches > 0 && Next.Value is "case" or "default");

			case TokenKind.OpenParen or TokenKind.OpenBrace:
			{
				var open  = Next.Kind;
				var close = open == TokenKind.OpenParen ? TokenKind.CloseParen : TokenKind.CloseBrace;
				var scan  = _index + 2;
				var depth = 1;

				while (scan < _tokens.Count && depth > 0 && _tokens[scan].Kind != TokenKind.EndOfFile)
				{
					if (_tokens[scan].Kind == open)  depth++;
					if (_tokens[scan].Kind == close) depth--;

					scan++;
				}

				if (depth > 0 || KindAt(scan) != TokenKind.Identifier || _tokens[scan].Value != "as")
					return false;

				// `as` heading a rule of its own on the next line is that rule's, as everywhere.
				_index = scan;

				var heads = StartsRule();

				_index = at;

				return !heads;
			}

			default:
				return BeginsOperand(Next.Kind);
		}
	}

	/// <summary>Whether a token of this kind can begin an operand: what may stand after <c>use</c> and after <c>in</c>.</summary>
	static bool BeginsOperand(TokenKind kind)
	{
		return kind is
			TokenKind.Identifier or TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.OpenBrace or
			TokenKind.At or TokenKind.HostExpression or TokenKind.BindingName or
			TokenKind.Character or TokenKind.String or
			TokenKind.CaseInsensitiveCharacter or TokenKind.CaseInsensitiveString or
			TokenKind.PositiveLookahead or TokenKind.NegativeLookahead;
	}

	/// <summary>
	/// <c>use X as Role</c>, then <c>in Body</c> or nothing: one glued operand each for X and the body, the
	/// role a word or a bracketed choice (<c>docs/internal/design/line-blocks.md</c> §2).
	/// </summary>
	/// <remarks>
	/// Each mistake is said once, where it stands, and read past so that the rest of the rule is read as
	/// written (<see cref="MalformedBlockBinding"/>, <see cref="BlockBindingNotOperand"/>).
	/// </remarks>
	Expr ParseBinding()
	{
		if (PastNesting())
			return TooDeep();

		try
		{
			var start       = Current.Position;
			var openerIndex = _index + 1;
			var openerAt    = Next.Position;
			var reported    = _diagnostics.Count;
			var lifted      = _lifted.Count;
			var named       = _substitutions;
			var told        = _toldDeep;
			var panic       = _panic;

			Take();                                 // `use`

			var opener = ParseGlued();

			// `use Marker & Gap as indent`: the opener is one operand, and an `as` ahead at the same depth,
			// before anything that ends the sequence, says that a sequence or a choice was meant as one.
			// Said once and read as if it had been bracketed, so the scope after it is read as written.
			if (At(TokenKind.Ampersand) || At(TokenKind.Bar))
			{
				var scan  = _index;
				var depth = 0;
				var asAt  = -1;

				while (scan < _tokens.Count && asAt < 0)
				{
					var kind = _tokens[scan].Kind;

					if (kind is TokenKind.EndOfFile or TokenKind.Arrow or TokenKind.Semicolon)
						break;

					if (kind is TokenKind.OpenParen or TokenKind.OpenBrace or TokenKind.OpenBracket)
						depth++;
					else if (kind is TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.CloseBracket && --depth < 0)
						break;
					else if (depth == 0 && kind is TokenKind.Comma)
						break;
					else if (depth == 0 && kind == TokenKind.Identifier)
					{
						var at = _index;

						_index = scan;

						var ends = StartsDeclaration() || AtKeyword("use");
						var isAs = !ends && AtSuffixKeyword("as");

						_index = at;

						if (ends)
							break;

						if (isAs)
							asAt = scan;
					}

					scan++;
				}

				if (asAt >= 0)
				{
					var before = _tokens[asAt - 1];

					// What the first reading said is said again by the second: it is undone, as
					// StartsCondition undoes a look.
					_diagnostics.RemoveRange(reported, _diagnostics.Count - reported);
					_lifted.RemoveRange(lifted, _lifted.Count - lifted);

					_substitutions = named;
					_toldDeep      = told;
					_panic         = panic;
					_index         = openerIndex;

					Report(
						MalformedBlockBinding,
						"'use' reads one operand before 'as': bracket a sequence or a choice that opens the block, " +
							"as in 'use (Marker & Gap) as indent'.",
						new Location(openerAt, before.Position + before.Length - openerAt));

					opener = new Expr.Group(ParseBody()) { At = From(openerAt) };
				}
			}

			// The opener is read whole, at once, and a recovery written on it would read a part of it. Where
			// it stands: on the opener, or on one of its glued operands, under any `with` written after it.
			foreach (var part in opener is Expr.Glued(var glued) ? glued : [opener])
			{
				var written = part;

				while (written is Expr.With or Expr.Marked)
					written = Dump.Children(written)[0];

				if (written is not Expr.Recovering(_, var sync, _))
					continue;

				// The word is the last token before what it skips to.
				var word = openerIndex;

				while (_tokens[word + 1].Position < sync.At.Position)
					word++;

				Report(
					MalformedBlockBinding,
					"A block binding's opener takes no 'recover': it is read whole, as one step, and opens the " +
						"block only where all of it is there. Drop the 'recover'.",
					new Location(_tokens[word].Position, _tokens[word].Length));

				break;
			}

			if (!TakeIfSuffixKeyword("as"))
			{
				Report(
					MalformedBlockBinding,
					"Expected 'as' after the operand that opens the block: 'use QuoteMark as prefix & Blocks'.");

				// A role written without its `as` is read as one; anything else is read past.
				if (!AtKeyword("prefix") && !AtKeyword("indent") && !At(TokenKind.OpenParen) || StartsRule())
				{
					SkipNested();

					return new Expr.Use(opener, UseRole.General, Missing(), null) { At = From(start) };
				}
			}

			var   role        = UseRole.General;
			Expr? roleOperand = null;

			if (AtKeyword("prefix") && !StartsRule())
			{
				Take();

				role = UseRole.Prefix;
			}
			else if (AtKeyword("indent") && !StartsRule())
			{
				Take();

				role = UseRole.Indent;
			}
			else if (At(TokenKind.OpenParen))
			{
				// An operand, so that what may follow one follows it here too: `as (P)*` repeats P.
				var operand = ParseQuantified();

				roleOperand = operand is Expr.Group(var choice) ? choice : operand;
			}
			else
			{
				Report(
					MalformedBlockBinding,
					"A block binding's role is 'prefix', 'indent' or a bracketed choice '(…)': " +
						"'use X as prefix', 'use X as indent', 'use X as (Blank | indent)'.");

				roleOperand = Missing();

				// A word in the role's place is read as the role meant; anything else is read past.
				if (!At(TokenKind.Identifier) || StartsDeclaration())
				{
					SkipNested();

					return new Expr.Use(opener, role, roleOperand, null) { At = From(start) };
				}

				Take();
			}

			// The long form: `in` is a word only here, and not where it heads a rule of its own.
			if (AtKeyword("in") && !StartsRule())
			{
				Take();

				if (BeginsOperand(Current.Kind) && !StartsDeclaration())
					return new Expr.Use(opener, role, roleOperand, ParseGlued()) { At = From(start) };

				Report(
					MalformedBlockBinding,
					"Expected the body after 'in': the one operand the block holds, as in 'use X as prefix in Lines'.");

				return new Expr.Use(opener, role, roleOperand, Missing()) { At = From(start) };
			}

			var binding = new Expr.Use(opener, role, roleOperand, null) { At = From(start) };

			// The short form reaches the rest of its sequence, through `&`; what ends a sequence may follow too.
			if (At(TokenKind.Ampersand) || At(TokenKind.Bar) || At(TokenKind.Arrow) || At(TokenKind.Comma) ||
				At(TokenKind.Semicolon) || At(TokenKind.CloseParen) || At(TokenKind.CloseBrace) ||
				At(TokenKind.CloseBracket) || AtEnd || StartsDeclaration() ||
				At(TokenKind.Less) && Next.Kind == TokenKind.Less ||
				At(TokenKind.Greater) && Next.Kind == TokenKind.Greater)
				return binding;

			if (At(TokenKind.Tilde))
			{
				Report(
					MalformedBlockBinding,
					"A block binding reaches the rest of its sequence through '&', not '~'. To bind exactly the " +
						"operand after it, write 'in': 'use X as prefix in Y'.");

				Take();

				return binding with { Body = ParseGlued(), At = From(start) };
			}

			if (At(TokenKind.Question) || At(TokenKind.Star) || At(TokenKind.Plus) || AtCount() ||
				AtSuffixKeyword("with") || AtSuffixKeyword("recover"))
				Report(
					BlockBindingNotOperand,
					"A block binding is not an operand, and takes no quantifier, 'with' or 'recover'. Bracket it " +
						"to repeat it: `(use '>' as prefix in Line)*`.");
			else
				Report(
					MalformedBlockBinding,
					"A block binding reaches the rest of its sequence through '&': 'use X as prefix & Y', or " +
						"'use X as prefix in Y' to bind exactly Y.");

			SkipNested();

			return binding;
		}
		finally
		{
			_nesting--;
		}
	}

	/// <summary>
	/// A block binding where an operand is read: told so, with the fix for the place, and read as if it had
	/// been bracketed — the short form with the rest of its sequence — so that one mistake costs one message.
	/// </summary>
	Expr ParseBindingAsOperand()
	{
		var start  = Current.Position;
		var at     = new Location(Current.Position, Current.Length);
		var before = _index > 0 ? _tokens[_index - 1].Kind : TokenKind.Unknown;
		var place  = before switch
		{
			TokenKind.Tilde =>
				"Bracket it, 'A ~ (use X as prefix in B)', or put the binding around the glued operands: " +
				"'use X as prefix in (A ~ B)'.",
			TokenKind.Colon =>
				"To capture what it reads, bracket it: 'q: (use QuoteMark as prefix & Blocks)'.",
			TokenKind.PositiveLookahead or TokenKind.NegativeLookahead =>
				"To look ahead at it, bracket it: '?=(use X as prefix in A)'.",
			_ =>
				"Bracket it: '(use X as prefix in A)'.",
		};

		Report(
			BlockBindingNotOperand,
			"A block binding is not an operand: it takes no quantifier, capture, 'with', 'recover' or look-ahead, " +
				"and stands on neither side of '~'. " + place,
			at);

		var elements = new List<Expr> { ParseBinding() };

		if (elements[0] is Expr.Use { Body: null })
			while (!_panic && TakeIf(TokenKind.Ampersand))
				elements.Add(ParseElement());

		var body = elements.Count == 1 ? elements[0] : new Expr.Sequence(elements) { At = From(start) };

		return new Expr.Group(body) { At = From(start) };
	}

	/// <summary>What stands where a part of a binding is missing: a reference to nothing, as the parser's other placeholders are.</summary>
	Expr Missing()
	{
		return new Expr.Reference(false, "", []) { At = new Location(Current.Position, 0) };
	}
}
