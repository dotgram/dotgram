using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule read by a scan keeps the character it stands on in one local, and a choice whose
/// alternatives all begin with a character loads it once for all of them. Whatever reads another
/// character into it — an alternative that reads further before it refuses, a look ahead, the look
/// behind a word literal carries in a grammar with a <c>wordboundary</c> — must not leave the next
/// alternative, or what follows the look, comparing the wrong one.
/// </summary>
/// <remarks>
/// <para>
/// It did: <c>('a' &amp; ['x'..'y'] | 'b') &amp; 'b'</c> read <c>ab</c>, the <c>b</c> after the
/// <c>a</c> taken for the second alternative's own; <c>'-' &amp; ("no" | '-')</c> read <c>-n</c>;
/// <c>=a o=</c> was refused where <c>("no" | 'a')</c> stood before whitespace and <c>'o'</c>, and a
/// look over such a rule answered the other way round. The reader and the engine read the rule
/// again in place where the scan refused, which hid the refusals, but took a scan that read for
/// its word, and a look has nothing to read again.
/// </para>
/// <para>
/// Every way of reading is held to <see cref="ReferenceInterpreter"/>: the reader, the engine and
/// the flat method, both carriers, the string form and the buffered one, on the rows below and on
/// a family of small grammars of the same shapes, with and without a word boundary and trivia.
/// </para>
/// <para>
/// The two rows of <c>=a o=</c> and two of the family's seeds, 1 and 3, already agree where the
/// refused scan is read again in place; they stay for the shape the defect was first seen in. Every
/// other row, and seeds 2 and 4, failed before the scan read the character again.
/// </para>
/// </remarks>
public sealed partial class ScanCharacterTests
{
	/// <summary>
	/// Every row agrees with the semantics read by the reader on the immediate carrier and by the engine on the tape, each
	/// over a string and a reader: DotGram.Tests.Slow reads them in every rendering, and the family of small grammars.
	/// </summary>
	[Theory]
	[MemberData(nameof(Rows))]
	public void Every_reading_agrees_with_the_semantics(string grammar, string[] inputs)
	{
		var wrong = Disagreements(grammar, inputs, everyRendering: false);

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}
}
