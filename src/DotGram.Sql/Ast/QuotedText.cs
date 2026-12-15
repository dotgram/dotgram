using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DotGram.Sql.Ast;

/// <summary>
/// The quoted text of a constant, read as each dialect reads it: what a string, a binary or a bit string written so holds,
/// with its quotes, doubled quotes, escapes and continued parts resolved.
/// </summary>
/// <remarks>
/// <para>
/// One reader per dialect, used by the builders, which make a literal's <c>Text</c> from what was written, and by the
/// writers, which print a literal's <see cref="LiteralSpelling.Written"/> only where it reads back as the literal's
/// <c>Text</c> — so the two never disagree on what a spelling says.
/// </para>
/// <para>
/// Each reader takes the literal from its first character through its last closing quote, the letter before the quote
/// included, and answers null where the dialect reads no such literal there, or refuses it: a writer hands it whatever a
/// tree holds, so it checks the whole text rather than trusting a grammar to have matched it.
/// </para>
/// </remarks>
static class QuotedText
{
	/// <summary>Which form a literal's written text is, read from its first characters.</summary>
	public static LiteralForm FormOf(string written)
	{
		if (written.Length >= 1 && written[0] == '$')
			return LiteralForm.Dollar;

		if (written.Length >= 2 && written[0] == '0' && (written[1] | 0x20) == 'x')
			return LiteralForm.ZeroX;

		if (written.Length >= 2 && (written[0] | 0x20) == 'e' && written[1] == '\'')
			return LiteralForm.Escape;

		if (written.Length >= 2 && (written[0] | 0x20) == 'u' && written[1] == '&')
			return LiteralForm.Unicode;

		return LiteralForm.Quoted;
	}

	/// <summary>A character string's value in the plain form every dialect reads: in quotes, a quote inside doubled.</summary>
	public static string Quote(string value)
	{
		return "'" + value.Replace("'", "''") + "'";
	}

	/// <summary>
	/// A character string's value in T-SQL's quotes. SQL Server drops a backslash before a line break inside a string, so
	/// a backslash the value holds there is written with a continuation after it, <c>\</c>, <c>\</c> and a line feed,
	/// which the server reads as the one backslash.
	/// </summary>
	public static string TransactSqlQuote(string value)
	{
		var quoted = Quote(value);

		if (quoted.IndexOf('\\') < 0)
			return quoted;

		var written = new StringBuilder(quoted.Length + 8);

		for (var at = 0; at < quoted.Length; at++)
		{
			written.Append(quoted[at]);

			if (quoted[at] == '\\' && at + 1 < quoted.Length && quoted[at + 1] is '\n' or '\r')
				written.Append("\\\n");
		}

		return written.ToString();
	}

	/// <summary>
	/// The spelling a builder keeps for a literal: none where what was written is the form a writer prints for the value
	/// anyway, which costs a plain literal nothing beside its text.
	/// </summary>
	public static LiteralSpelling? Spelling(string written, bool plain, char? unicodeEscape = null)
	{
		return plain && unicodeEscape is null ? null : new LiteralSpelling(written, unicodeEscape);
	}

	// ── Character strings ─────────────────────────────────────────────────────

	/// <summary>
	/// A character string's value as <paramref name="dialect"/> reads <paramref name="written"/>, and whether a national
	/// one's <c>N</c> began it; null where the dialect reads no string so written, or refuses it. <paramref name="plain"/>
	/// says the text is what a writer prints for the value: one part in quotes, after no letter or a capital <c>N</c>.
	/// </summary>
	/// <param name="unicodeEscape">A <c>U&amp;'…'</c> string's escape character, which its <c>UESCAPE</c> named; null for the default, <c>\</c>.</param>
	public static string? String(SqlDialect dialect, string written, char? unicodeEscape, out bool national, out bool plain)
	{
		national = false;
		plain    = false;

		if (written.Length == 0)
			return null;

		switch (dialect)
		{
			case SqlDialect.TransactSql:
				return TransactSqlString(written, out national, out plain);

			case SqlDialect.PostgreSql:
				return PostgreSqlString(written, unicodeEscape, out national, out plain);

			default:
				return StandardString(written, unicodeEscape, out national, out plain);
		}
	}

	/// <summary>
	/// The value of the string part of a date, an interval or a typed constant, <c>'…'</c> after the key word or the type:
	/// a string with no letter before it in any form the dialect reads there.
	/// </summary>
	public static string? Typed(SqlDialect dialect, string written, out bool plain)
	{
		var value = String(dialect, written, null, out var national, out plain);

		return national ? null : value;
	}

	/// <summary>
	/// T-SQL: Constants (Transact-SQL). <c>'…'</c> or <c>N'…'</c>, one part, <c>''</c> for a quote; and a backslash before a
	/// line break is a continuation, which SQL Server drops: with a line feed after it, or a carriage return and a line feed,
	/// all of it; with a carriage return alone, the backslash.
	/// </summary>
	static string? TransactSqlString(string written, out bool national, out bool plain)
	{
		var at = 0;

		national = false;
		plain    = false;

		if ((written[0] | 0x20) == 'n')
		{
			national = true;
			at       = 1;
		}

		var value = Part(written, ref at);

		if (value is null || at != written.Length)
			return null;

		plain = written[0] is '\'' or 'N';

		if (value.IndexOf('\\') < 0)
			return value;

		var continued = new StringBuilder(value.Length);

		for (var i = 0; i < value.Length; i++)
		{
			if (value[i] == '\\' && i + 1 < value.Length && value[i + 1] is '\n' or '\r')
			{
				if (value[i + 1] == '\n')
					i++;
				else if (i + 2 < value.Length && value[i + 2] == '\n')
					i += 2;

				plain = false;
				continue;
			}

			continued.Append(value[i]);
		}

		return continued.ToString();
	}

	/// <summary>
	/// SQL:2023 §5.3: <c>'…'</c>, <c>N'…'</c> and <c>U&amp;'…'</c>, each in parts a separator may divide — spaces and
	/// comments, a simple one ended by a line break. A Unicode escape is the reverse solidus, which is all the standard's
	/// <c>UESCAPE</c> reads; an escape character that is no escape stands for itself, as the grammar reads it.
	/// </summary>
	static string? StandardString(string written, char? unicodeEscape, out bool national, out bool plain)
	{
		var at      = 0;
		var unicode = false;

		national = false;
		plain    = false;

		if ((written[0] | 0x20) == 'n')
		{
			national = true;
			at       = 1;
		}
		else if (written.Length > 2 && (written[0] | 0x20) == 'u' && written[1] == '&')
		{
			unicode = true;
			at      = 2;
		}

		if (unicodeEscape is not (null or '\\'))
			return null;

		var parts = Parts(written, ref at, StandardSeparator, out var single);

		if (parts is null || at != written.Length)
			return null;

		plain = single && !unicode && written[0] is '\'' or 'N';

		return unicode ? StandardUnicode(parts) : parts;
	}

	/// <summary>A standard Unicode string's escapes resolved: <c>\XXXX</c>, <c>\+XXXXXX</c>, and <c>\\</c> for itself.</summary>
	static string? StandardUnicode(string body)
	{
		if (body.IndexOf('\\') < 0)
			return body;

		var value = new StringBuilder(body.Length);

		for (var at = 0; at < body.Length; at++)
		{
			var c = body[at];

			if (c != '\\')
			{
				value.Append(c);
				continue;
			}

			if (at + 1 < body.Length && body[at + 1] == '\\')
			{
				value.Append('\\');
				at++;
				continue;
			}

			var code = UnicodeEscape(body, at + 1, out var length);

			if (code < 0)
			{
				value.Append(c);
				continue;
			}

			if (!AppendCode(value, code))
				return null;

			at += length;
		}

		return value.ToString();
	}

	/// <summary>
	/// PostgreSQL: Lexical Structure, Constants. <c>'…'</c>, <c>N'…'</c>, <c>E'…'</c>, <c>U&amp;'…'</c> in parts a line
	/// break must divide, and <c>$tag$…$tag$</c>, with <c>standard_conforming_strings</c> on. A continued part is read
	/// in the first part's form, a Unicode escape over the whole literal, and the bytes an escape string's escapes
	/// name must be UTF-8 over the whole literal; the server refuses a zero character and a lone surrogate.
	/// </summary>
	static string? PostgreSqlString(string written, char? unicodeEscape, out bool national, out bool plain)
	{
		national = false;
		plain    = false;

		if (written[0] == '$')
			return unicodeEscape is null ? Dollar(written) : null;

		var at     = 0;
		var form   = LiteralForm.Quoted;
		var letter = written[0] | 0x20;

		if (letter == 'n')
		{
			national = true;
			at       = 1;
		}
		else if (letter == 'e')
		{
			form = LiteralForm.Escape;
			at   = 1;
		}
		else if (letter == 'u' && written.Length > 2 && written[1] == '&')
		{
			form = LiteralForm.Unicode;
			at   = 2;
		}

		if (unicodeEscape is not null && (form != LiteralForm.Unicode || !IsUnicodeEscape(unicodeEscape.Value)))
			return null;

		if (form == LiteralForm.Escape)
			return Escaped(written, at);

		var parts = Parts(written, ref at, PostgreSqlSeparator, out var single);

		if (parts is null || at != written.Length || parts.IndexOf('\0') >= 0)
			return null;

		if (form == LiteralForm.Unicode)
			return PostgreSqlUnicode(parts, unicodeEscape ?? '\\');

		plain = single && written[0] is '\'' or 'N';

		return parts;
	}

	/// <summary>
	/// PostgreSQL: whether a character may be a Unicode string's escape: one that is no hexit, no <c>+</c>, no quote of
	/// either kind and no space.
	/// </summary>
	public static bool IsUnicodeEscape(char c)
	{
		return !Uri.IsHexDigit(c) && c != '+' && c != '\'' && c != '"' && !char.IsWhiteSpace(c);
	}

	/// <summary>A dollar-quoted string's body: everything between its two tags, which no character escapes.</summary>
	static string? Dollar(string written)
	{
		var close = written.IndexOf('$', 1);

		if (close < 0)
			return null;

		for (var at = 1; at < close; at++)
		{
			var c = written[at];

			if (!(char.IsLetter(c) || c == '_' || c >= '\u0080' || at > 1 && c is >= '0' and <= '9'))
				return null;
		}

		var tag = written.Substring(0, close + 1);

		// The first closing tag after the opening one ends the string, so it must be the last characters: one that
		// overlaps them, `$a$$a$a$`, closes it before them, and what follows is no part of it.
		if (written.Length < 2 * tag.Length || written.IndexOf(tag, tag.Length, StringComparison.Ordinal) != written.Length - tag.Length)
			return null;

		var body = written.Substring(tag.Length, written.Length - 2 * tag.Length);

		return body.IndexOf('\0') >= 0 ? null : body;
	}

	/// <summary>
	/// An escape string's value: <c>\b \f \n \r \t \v</c>, octal and hexadecimal byte values, <c>\uXXXX</c> and
	/// <c>\UXXXXXXXX</c>, and any other character after a backslash for itself, in every part.
	/// </summary>
	static string? Escaped(string written, int at)
	{
		var value   = new StringBuilder(written.Length);
		var bytes   = new List<byte>();
		var high    = -1;
		var started = false;

		while (true)
		{
			if (started)
			{
				var next = PostgreSqlSeparator(written, at);

				if (next <= at || next >= written.Length || written[next] != '\'')
					break;

				at = next;
			}

			started = true;

			if (at >= written.Length || written[at] != '\'')
				return null;

			at++;

			while (true)
			{
				if (at >= written.Length)
					return null;

				var c = written[at];

				if (c == '\'')
				{
					if (at + 1 < written.Length && written[at + 1] == '\'')
					{
						if (!Character(value, bytes, ref high, '\''))
							return null;

						at += 2;
						continue;
					}

					at++;
					break;
				}

				if (c != '\\')
				{
					if (char.IsHighSurrogate(c) && at + 1 < written.Length && char.IsLowSurrogate(written[at + 1]))
					{
						if (!Flush(value, bytes) || high >= 0)
							return null;

						value.Append(c).Append(written[at + 1]);
						at += 2;
						continue;
					}

					if (!Character(value, bytes, ref high, c))
						return null;

					at++;
					continue;
				}

				if (at + 1 >= written.Length)
					return null;

				var e = written[at + 1];

				at += 2;

				switch (e)
				{
					case 'b' or 'f' or 'n' or 'r' or 't' or 'v':
						if (!Character(value, bytes, ref high, e switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => '\v' }))
							return null;

						break;

					case >= '0' and <= '7':
					{
						var code = e - '0';
						var end  = at;

						while (end < written.Length && end < at + 2 && written[end] is >= '0' and <= '7')
						{
							code = code * 8 + (written[end] - '0');
							end++;
						}

						at = end;

						if (high >= 0)
							return null;

						bytes.Add((byte)(code & 0xFF));
						break;
					}

					case 'x' when at < written.Length && Uri.IsHexDigit(written[at]):
					{
						var code = Uri.FromHex(written[at]);

						at++;

						if (at < written.Length && Uri.IsHexDigit(written[at]))
						{
							code = code * 16 + Uri.FromHex(written[at]);
							at++;
						}

						if (high >= 0)
							return null;

						bytes.Add((byte)code);
						break;
					}

					case 'u' or 'U':
					{
						var digits = e == 'u' ? 4 : 8;

						if (at + digits > written.Length || !int.TryParse(written.Substring(at, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) || code < 0)
							return null;

						at += digits;

						if (!Code(value, bytes, ref high, code))
							return null;

						break;
					}

					// A character outside the first plane after a backslash stands for itself, both its halves.
					case var first when char.IsHighSurrogate(first) && at < written.Length && char.IsLowSurrogate(written[at]):
						if (!Flush(value, bytes) || high >= 0)
							return null;

						value.Append(first).Append(written[at]);
						at++;
						break;

					default:
						if (!Character(value, bytes, ref high, e))
							return null;

						break;
				}
			}

			// A surrogate pair is two escapes side by side; a part's end divides them.
			if (high >= 0)
				return null;
		}

		if (at != written.Length || !Flush(value, bytes))
			return null;

		var result = value.ToString();

		return result.IndexOf('\0') >= 0 ? null : result;
	}

	/// <summary>One character of an escape string, after the bytes before it, which must be whole UTF-8 by then.</summary>
	static bool Character(StringBuilder value, List<byte> bytes, ref int high, char c)
	{
		if (high >= 0 || char.IsSurrogate(c) || !Flush(value, bytes))
			return false;

		value.Append(c);

		return true;
	}

	/// <summary>A code point a Unicode escape names, the first half of a surrogate pair waiting for its second.</summary>
	static bool Code(StringBuilder value, List<byte> bytes, ref int high, int code)
	{
		if (!Flush(value, bytes))
			return false;

		if (high >= 0)
		{
			if (code is < 0xDC00 or > 0xDFFF)
				return false;

			value.Append((char)high).Append((char)code);
			high = -1;

			return true;
		}

		if (code is >= 0xD800 and <= 0xDBFF)
		{
			high = code;

			return true;
		}

		return AppendCode(value, code);
	}

	/// <summary>The bytes the escapes named so far, as UTF-8; false where they are not.</summary>
	static bool Flush(StringBuilder value, List<byte> bytes)
	{
		if (bytes.Count == 0)
			return true;

		string text;

		try
		{
			text = Strict.GetString(bytes.ToArray());
		}
		catch (DecoderFallbackException)
		{
			return false;
		}

		value.Append(text);
		bytes.Clear();

		return true;
	}

	static readonly UTF8Encoding Strict = new(false, true);

	/// <summary>
	/// A PostgreSQL Unicode string's escapes resolved over the whole literal: <c>eXXXX</c>, <c>e+XXXXXX</c>, and the
	/// escape doubled for itself; a surrogate pair is two escapes side by side. Anything else after the escape, a zero
	/// character and a lone surrogate are refused, as the server refuses them.
	/// </summary>
	static string? PostgreSqlUnicode(string body, char escape)
	{
		if (body.IndexOf(escape) < 0)
			return body;

		var value = new StringBuilder(body.Length);
		var high  = -1;

		for (var at = 0; at < body.Length; at++)
		{
			var c = body[at];

			if (c != escape)
			{
				if (high >= 0)
					return null;

				value.Append(c);
				continue;
			}

			if (at + 1 < body.Length && body[at + 1] == escape)
			{
				if (high >= 0)
					return null;

				value.Append(escape);
				at++;
				continue;
			}

			var code = UnicodeEscape(body, at + 1, out var length);

			if (code < 0)
				return null;

			at += length;

			if (high >= 0)
			{
				if (code is < 0xDC00 or > 0xDFFF)
					return null;

				value.Append((char)high).Append((char)code);
				high = -1;
				continue;
			}

			if (code is >= 0xD800 and <= 0xDBFF)
			{
				high = code;
				continue;
			}

			if (!AppendCode(value, code))
				return null;
		}

		return high >= 0 ? null : value.ToString();
	}

	/// <summary>
	/// The code point of a Unicode escape whose character stands before <paramref name="at"/>: four hexits, or <c>+</c> and
	/// six; -1 where neither follows. <paramref name="length"/> is how many characters it took after the escape.
	/// </summary>
	static int UnicodeEscape(string body, int at, out int length)
	{
		length = 0;

		if (at < body.Length && body[at] == '+')
		{
			if (Hexits(body, at + 1, 6) is { } six)
			{
				length = 7;

				return six;
			}

			return -1;
		}

		if (Hexits(body, at, 4) is { } four)
		{
			length = 4;

			return four;
		}

		return -1;
	}

	static int? Hexits(string text, int at, int count)
	{
		if (at + count > text.Length)
			return null;

		var code = 0;

		for (var i = at; i < at + count; i++)
		{
			if (!Uri.IsHexDigit(text[i]))
				return null;

			code = code * 16 + Uri.FromHex(text[i]);
		}

		return code;
	}

	/// <summary>A code point appended as UTF-16; false for zero, a surrogate, or one past the last.</summary>
	static bool AppendCode(StringBuilder value, int code)
	{
		if (code is <= 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF))
			return false;

		if (code < 0x10000)
			value.Append((char)code);
		else
			value.Append(char.ConvertFromUtf32(code));

		return true;
	}

	// ── Binary and bit strings ────────────────────────────────────────────────

	/// <summary>
	/// A binary string's hex digits, in capitals, as <paramref name="dialect"/> reads <paramref name="written"/>: T-SQL's
	/// <c>0x0A</c>, which a backslash and a line break may continue and whose odd count of digits is read with a zero in
	/// front, and the standard's <c>X'0A'</c>, in parts, spaces
	/// between its digits. Null where the dialect reads no binary string so written. <paramref name="plain"/> says the text
	/// is what the dialect's writer prints for the digits: <c>0x</c> and capitals, or <c>X'…'</c> and capitals.
	/// </summary>
	public static string? Binary(SqlDialect dialect, string written, out bool plain)
	{
		plain = false;

		switch (dialect)
		{
			case SqlDialect.TransactSql:
				return ZeroX(written, out plain);

			case SqlDialect.StandardSql:
			{
				if (written.Length < 3 || (written[0] | 0x20) != 'x' || written[1] != '\'')
					return null;

				var at    = 1;
				var parts = Parts(written, ref at, StandardSeparator, out var single);

				if (parts is null || at != written.Length)
					return null;

				var digits = new StringBuilder(parts.Length);

				foreach (var c in parts)
				{
					if (Uri.IsHexDigit(c))
						digits.Append(char.ToUpperInvariant(c));
					else if (c != ' ')
						return null;
				}

				var text = digits.ToString();

				plain = single && written[0] == 'X' && parts.Length == text.Length && string.CompareOrdinal(parts, text) == 0;

				return text;
			}

			default:
				return null;
		}
	}

	/// <summary>T-SQL's binary string: <c>0x</c>, hex digits, and more after a backslash that ends a line.</summary>
	static string? ZeroX(string written, out bool plain)
	{
		plain = false;

		if (written.Length < 2 || written[0] != '0' || (written[1] | 0x20) != 'x')
			return null;

		// The common case, `0x` and an even count of digits in capitals, is its own text after the introducer.
		if (written[1] == 'x' && written.Length % 2 == 0 && UpperHexits(written, 2))
		{
			plain = true;

			return written.Substring(2);
		}

		var digits = new StringBuilder(written.Length);

		for (var at = 2; at < written.Length; at++)
		{
			var c = written[at];

			if (Uri.IsHexDigit(c))
			{
				digits.Append(char.ToUpperInvariant(c));
				continue;
			}

			if (c != '\\')
				return null;

			// SQL Server continues a binary string after a backslash and a line feed, or a carriage return and a line feed;
			// a backslash and a carriage return alone end it, and are the literal's last characters here.
			if (at + 1 < written.Length && written[at + 1] == '\n')
				at++;
			else if (at + 2 < written.Length && written[at + 1] == '\r' && written[at + 2] == '\n')
				at += 2;
			else if (at + 2 == written.Length && written[at + 1] == '\r')
				at++;
			else
				return null;
		}

		// An odd count of digits is read with a zero in front, `0x123` as `0x0123`.
		if (digits.Length % 2 == 1)
			digits.Insert(0, '0');

		var text = digits.ToString();

		plain = written[1] == 'x' && written.Length == text.Length + 2 && string.CompareOrdinal(written, 2, text, 0, text.Length) == 0;

		return text;
	}

	/// <summary>
	/// A bit string's digits as <paramref name="dialect"/> reads <paramref name="written"/>, hex digits in capitals:
	/// SQL-92's <c>B'0101'</c>, and PostgreSQL's <c>B'…'</c> and <c>X'…'</c>, in parts, whose characters the server checks
	/// after the syntax. Null where the dialect reads no bit string so written. <paramref name="plain"/> says the text is
	/// what a writer prints: a capital letter, one part, capitals.
	/// </summary>
	public static string? Bits(SqlDialect dialect, string written, out bool hexadecimal, out bool plain)
	{
		hexadecimal = false;
		plain       = false;

		if (written.Length < 3 || written[1] != '\'' || dialect == SqlDialect.TransactSql)
			return null;

		var letter = written[0] | 0x20;

		if (letter != 'b' && !(letter == 'x' && dialect == SqlDialect.PostgreSql))
			return null;

		hexadecimal = letter == 'x';

		var at     = 1;
		var single = true;
		var parts  = dialect == SqlDialect.PostgreSql ? Parts(written, ref at, PostgreSqlSeparator, out single) : Part(written, ref at);

		if (parts is null || at != written.Length || parts.IndexOf('\'') >= 0)
			return null;

		if (dialect != SqlDialect.PostgreSql)
		{
			foreach (var c in parts)
			{
				if (c is not ('0' or '1'))
					return null;
			}
		}

		var text = hexadecimal ? UpperHexits(parts) : parts;

		plain = single && written[0] is 'B' or 'X' && string.CompareOrdinal(parts, text) == 0;

		return text;
	}

	/// <summary>Whether the text is hex digits from <paramref name="at"/> on, those above nine in capitals.</summary>
	static bool UpperHexits(string text, int at)
	{
		for (var i = at; i < text.Length; i++)
		{
			if (text[i] is not (>= '0' and <= '9' or >= 'A' and <= 'F'))
				return false;
		}

		return true;
	}

	static string UpperHexits(string text)
	{
		foreach (var c in text)
		{
			if (c is >= 'a' and <= 'f')
			{
				var upper = text.ToCharArray();

				for (var at = 0; at < upper.Length; at++)
				{
					if (upper[at] is >= 'a' and <= 'f')
						upper[at] = (char)(upper[at] - 0x20);
				}

				return new string(upper);
			}
		}

		return text;
	}

	// ── Parts and separators ──────────────────────────────────────────────────

	/// <summary>
	/// The bodies of a literal's parts from the quote at <paramref name="at"/>, joined, a doubled quote in each made one,
	/// and <paramref name="at"/> moved past the last; null where no quoted part stands there. Another part follows where
	/// <paramref name="separator"/> reads a separator up to a quote. <paramref name="single"/> says there was one part.
	/// </summary>
	static string? Parts(string written, ref int at, Func<string, int, int> separator, out bool single)
	{
		single = true;

		var first = Part(written, ref at);

		if (first is null || at == written.Length)
			return first;

		var joined = new StringBuilder(first);

		while (at < written.Length)
		{
			var next = separator(written, at);

			if (next <= at || next >= written.Length || written[next] != '\'')
				return null;

			at = next;

			var part = Part(written, ref at);

			if (part is null)
				return null;

			joined.Append(part);
			single = false;
		}

		return joined.ToString();
	}

	/// <summary>One quoted part from the quote at <paramref name="at"/>: its body with a doubled quote made one.</summary>
	static string? Part(string written, ref int at)
	{
		if (at >= written.Length || written[at] != '\'')
			return null;

		var start   = at + 1;
		var doubled = false;
		var i       = start;

		while (true)
		{
			var close = written.IndexOf('\'', i);

			if (close < 0)
				return null;

			if (close + 1 < written.Length && written[close + 1] == '\'')
			{
				doubled = true;
				i       = close + 2;
				continue;
			}

			at = close + 1;

			var body = written.Substring(start, close - start);

			return doubled ? body.Replace("''", "'") : body;
		}
	}

	/// <summary>
	/// PostgreSQL's separator between a string's parts, scan.l's <c>whitespace_with_newline</c>: spaces and simple
	/// comments, each comment ended by a line break, and a line break among them. Where it ends, or <paramref name="at"/>
	/// where none stands there.
	/// </summary>
	static int PostgreSqlSeparator(string written, int at)
	{
		var i       = at;
		var newline = false;

		while (i < written.Length)
		{
			var c = written[i];

			if (c is '\n' or '\r')
			{
				newline = true;
				i++;
			}
			else if (c is ' ' or '\t' or '\f' or '\v')
			{
				i++;
			}
			else if (c == '-' && i + 1 < written.Length && written[i + 1] == '-')
			{
				var end = written.IndexOfAny(LineBreaks, i);

				if (end < 0)
					return at;

				i = end;
			}
			else
			{
				break;
			}
		}

		return newline ? i : at;
	}

	static readonly char[] LineBreaks = ['\n', '\r'];

	/// <summary>
	/// The standard's separator between a literal's parts: spaces, simple comments each ended by a line break, and
	/// bracketed ones, which nest. Where it ends, or <paramref name="at"/> where none stands there.
	/// </summary>
	static int StandardSeparator(string written, int at)
	{
		var i = at;

		while (i < written.Length)
		{
			var c = written[i];

			if (c is >= '\t' and <= '\r' or '\u0085' || char.GetUnicodeCategory(c) is UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
			{
				i++;
			}
			else if (c == '-' && i + 1 < written.Length && written[i + 1] == '-')
			{
				var end = written.IndexOfAny(StandardLineBreaks, i);

				if (end < 0)
					return at;

				i = end + 1;
			}
			else if (c == '/' && i + 1 < written.Length && written[i + 1] == '*')
			{
				var depth = 1;

				i += 2;

				while (depth > 0)
				{
					if (i + 1 >= written.Length)
						return at;

					if (written[i] == '/' && written[i + 1] == '*')
					{
						depth++;
						i += 2;
					}
					else if (written[i] == '*' && written[i + 1] == '/')
					{
						depth--;
						i += 2;
					}
					else
					{
						i++;
					}
				}
			}
			else
			{
				break;
			}
		}

		return i;
	}

	static readonly char[] StandardLineBreaks = ['\n', '\r', '\u0085', '\u2028', '\u2029'];
}
