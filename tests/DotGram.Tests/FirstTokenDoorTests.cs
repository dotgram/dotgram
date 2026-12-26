using System;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A call the token in hand cannot begin is not made where nothing would come of it: by the quiet
/// reading before an alternative tried in order, and by either reading before the subject of a
/// look. What is answered, and where and how a refusal is said, stay as they were.
/// </summary>
/// <remarks>
/// <para>
/// <c>Tail = '.' &amp; Name &amp; Tail | '[' &amp; Name &amp; ']' &amp; Tail | none</c> after every
/// name was a call of each alternative that refused at its first token; in the SQL grammars a
/// fifth to a half of all the calls a reader made were of that kind. The quiet reading keeps only
/// how far it got, so it tests the token first; the reading that records, which runs only to say a refusal, calls every
/// alternative from where the quiet reading got, so that a message names everything it named. A
/// look records nothing, so its subject is not called where it cannot begin — except at the end of
/// the input, where running out is said.
/// </para>
/// <para>
/// Held here: that the doors are written, and not where they would change how often code of the
/// host is asked; and the answers and the refusals, word for word and place for place, where a
/// door stands at the place refused and where doors stand below it.
/// </para>
/// </remarks>
public sealed class FirstTokenDoorTests
{
	/// <summary>A door before the second alternative of a choice tried in order, as it is written.</summary>
	const string ChoiceDoor = "if (q0 < 0 && ((open0 && (c == ";

	const string Words =
		"""
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Word = ['a'..'z']+
		}

		""";

	/// <summary>
	/// A name and what may follow it, then a semicolon: the tail is tried in order, its last
	/// alternative empty.
	/// </summary>
	const string Tails = Words +
		"""
		Start : @string = n: Name & t: Tail & ';' => @(n + t)
		Name  : @string = w: Lexical.Word => @(w)
		Tail  : @string
			= '.' & m: Name & t: Tail       => @("." + m + t)
			| '[' & m: Name & ']' & t: Tail => @("[" + m + "]" + t)
			| none                          => @("")
		parse Start
		""";

	/// <summary>The same, with an alternative a guard begins.</summary>
	const string Guarded = Words +
		"""
		Start : @string = n: Name & t: Tail & ';' => @(n + t)
		Name  : @string = w: Lexical.Word => @(w)
		Tail  : @string
			= '.' & m: Name & t: Tail         => @("." + m + t)
			| when @(Asked()) & b: Bang       => @(b)
			| '[' & m: Name & ']' & t: Tail   => @("[" + m + "]" + t)
			| none                            => @("")
		Bang  : @string = '!' & t: Tail => @("!" + t)
		parse Start
		""";

	/// <summary>A name that is not a keyword followed by a name, said by a look whose subject is more than a token.</summary>
	const string Looked = Words +
		"""
		Start   : @string = ?!Keyword & n: Name & t: Tail & ';' => @(n + t)
		Keyword           = ("if"i | "do"i) & Name
		Name    : @string = w: Lexical.Word => @(w)
		Tail    : @string
			= '.' & m: Name & t: Tail       => @("." + m + t)
			| '[' & m: Name & ']' & t: Tail => @("[" + m + "]" + t)
			| none                          => @("")
		parse Start
		""";

	const string Host =
		"""
		public static int Asks;

		static bool Asked()
		{
			Asks++;

			return true;
		}
		""";

	[Theory]
	[InlineData("a;",           true,  "a",           0,  null)]
	[InlineData("a.b;",         true,  "a.b",         0,  null)]
	[InlineData("a[b].c;",      true,  "a[b].c",      0,  null)]
	[InlineData("a.b[c].d[e];", true,  "a.b[c].d[e]", 0,  null)]
	[InlineData("",             false, null,          0,  "Expected Name.")]
	[InlineData("a",            false, null,          1,  "Expected '.', '[' or ';'.")]
	[InlineData("a b",          false, null,          2,  "Expected '.', '[' or ';'.")] // refused where the doors stand: the tail is asked there, and said
	[InlineData("a.b c",        false, null,          4,  "Expected '.', '[' or ';'.")]
	[InlineData("a.b.c.d.e f",  false, null,          10, "Expected '.', '[' or ';'.")] // and with doors below the furthest refusal
	[InlineData("a[b c",        false, null,          4,  "Expected ']'.")]
	[InlineData("a[b].",        false, null,          5,  "Expected Name.")]
	[InlineData("a.;",          false, null,          2,  "Expected Name.")]
	[InlineData("a;b",          false, null,          2,  "Expected end of input.")]
	public void A_choice_answers_as_it_did(string input, bool taken, string? value, long position, string? error)
	{
		var (type, source) = Reader(Tails, "");

		Assert.Contains(ChoiceDoor, source, StringComparison.Ordinal);
		Assert.Equal<(bool, object?, string?, long)>((taken, value, error, position), Read(type, input));
	}

	[Theory]
	// A quiet reading asks the guard only where the token in hand can follow it (docs/syntax.md §7.2:
	// a guard may be left uncalled there): where it is '!', and nowhere else.
	[InlineData("a;",           true,  "a",           0,  null,                             0)]
	[InlineData("a.b;",         true,  "a.b",         0,  null,                             0)]
	[InlineData("a[b].c;",      true,  "a[b].c",      0,  null,                             0)]
	[InlineData("a!;",          true,  "a!",          0,  null,                             1)]
	// And once by the reading that says the refusal, whose message names what the guarded alternative
	// begins with.
	[InlineData("a b",          false, null,          2,  "Expected '.', '!', '[' or ';'.", 1)]
	[InlineData("a.b.c.d.e f",  false, null,          10, "Expected '.', '!', '[' or ';'.", 1)]
	public void A_guard_that_begins_an_alternative_is_asked_as_it_was(
		string input, bool taken, string? value, long position, string? error, int asks)
	{
		var (type, _) = Reader(Guarded, Host);

		Assert.Equal<(bool, object?, string?, long)>((taken, value, error, position), Read(type, input));
		Assert.Equal(asks, Asks(type));
	}

	[Theory]
	[InlineData("a;",    true,  "a",   0, null)]
	[InlineData("ifa;",  true,  "ifa", 0, null)]
	[InlineData("if;",   true,  "if",  0, null)]
	[InlineData("if a;", false, null,  0, "Input does not match 'Start'.")] // the look holds: refused where it stands
	[InlineData("a b",   false, null,  2, "Expected '.', '[' or ';'.")]
	[InlineData("if",    false, null,  2, "Expected '.', '[' or ';'.")]
	[InlineData("",      false, null,  0, "Expected Name.")]                // at the end the subject is asked as before
	public void A_look_answers_as_it_did(string input, bool taken, string? value, long position, string? error)
	{
		var (type, source) = Reader(Looked, "");

		Assert.Contains(") ? ReadPart", source, StringComparison.Ordinal);
		Assert.Equal<(bool, object?, string?, long)>((taken, value, error, position), Read(type, input));
	}

	static (Type Type, string Source) Reader(string grammar, string host)
	{
		var source = Written(grammar);

		return (EmittedCode.Compile(source, declarationMembers: host).GetType("Grammar")!, source);
	}

	static string Written(string grammar)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = true,
			Direct        = true,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		return compiled.Sources[0].Text;
	}

	static (bool IsSuccess, object? Value, string? Error, long Position) Read(Type type, string input)
	{
		type.GetField("Asks")?.SetValue(null, 0);

		return EmittedCode.Match(type.Assembly, "Grammar", "TryParseStart", input);
	}

	static int Asks(Type type)
	{
		return (int)type.GetField("Asks")!.GetValue(null)!;
	}
}
