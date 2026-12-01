using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;

using DotGram.Web;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A header field refused after a long run costs what the run is long, not its square or its cube.
/// </summary>
/// <remarks>
/// <para>
/// HTTP's optional whitespace sits on both sides of a reading that may take nothing: an empty
/// parameter in a media type (<c>;   ;</c>), a Link parameter with no value, an empty Forwarded
/// element at the head of the field. While a run of OWS could hand characters back, a refused field
/// tried every way of sharing a run of spaces between the OWS before such a reading and the OWS
/// after it, and each try read the field again from its start. That is cubic in the run: 1,600
/// spaces cost 2.6 s in a Content-Type, 2.9 s in a Forwarded field and 0.7 s in a Link field, and a
/// header line of the 8 KB a server commonly allows would have cost minutes of a core per request.
/// The whitespace is interior in two of the three, so trimming the field does not help.
/// </para>
/// <para>
/// A Structured Field's key and token were the milder form of the same thing: a run that could
/// hand characters back where nothing after it could take one, so a refusal after a long key or
/// token gave it back a character at a time and read the field again each time. Quadratic, 25 ms
/// at 6,400 characters.
/// </para>
/// <para>
/// A run of anything a reading gives back one at a time is the same thing again, where each piece
/// it gives back makes the field be read from its start once more: the parameters of a media type
/// (<c>a/b;;;</c>), the members of a Structured Field dictionary, the inside of an unclosed
/// comment, quoted string or domain literal in an address, and the commas of an address list's
/// null members. Quadratic: 0.9 s explaining the refusal of a media type of eight thousand
/// <c>;</c>, and 1.3 s refusing an address list that was <c>(</c> and eight thousand characters.
/// </para>
/// <para>
/// The refusal ladders hold the same shapes to a class, but only report a class that got worse.
/// This holds them to a budget at a header's length, which fails, and in a second and a half, the
/// day a run of OWS gives characters back again. The abandoned read goes on until the process ends,
/// as in <see cref="WebRefusalScalingTests"/>.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class WebRunRefusalTests
{
	static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(1_500);

	/// <summary>A header line of the length servers commonly allow.</summary>
	const int Header = 8_000;

	[Theory]
	[InlineData("a media type with spaces between two parameters")]
	[InlineData("an Accept field with spaces after a parameter")]
	[InlineData("a Forwarded field that begins with spaces")]
	[InlineData("a Link field with spaces after a parameter name")]
	[InlineData("a Structured Field item that is a long token")]
	[InlineData("a Structured Field dictionary with a long key")]
	[InlineData("a media type with many empty parameters")]
	[InlineData("a media type with many empty parameters, explained")]
	[InlineData("an Accept field with many empty parameters")]
	[InlineData("an Accept field with many empty parameters, explained")]
	[InlineData("an Accept field with many parameters")]
	[InlineData("an Accept field with many parameters, explained")]
	[InlineData("a Link field with many parameters")]
	[InlineData("a Link field with many parameters, explained")]
	[InlineData("a Forwarded field with a name written again and again")]
	[InlineData("a Forwarded field with a name written again and again, explained")]
	[InlineData("a Content-Disposition field with a name written again and again")]
	[InlineData("a Content-Disposition field with a name written again and again, explained")]
	[InlineData("a Structured Field dictionary with many members")]
	[InlineData("a Structured Field dictionary with many members, explained")]
	[InlineData("an address list with an unclosed comment")]
	[InlineData("an address list with an unclosed comment of quoted pairs")]
	[InlineData("a mailbox with an unclosed quoted string")]
	[InlineData("an addr-spec with an unclosed comment")]
	[InlineData("an addr-spec with an unclosed domain literal")]
	[InlineData("a mailbox list of null members")]
	[InlineData("a group of null members")]
	public async Task A_refusal_after_a_long_run_is_linear_in_it(string shape)
	{
		var (text, refuse) = Reader(shape);

		// The texts are made once, outside every timing: what is timed is the reading. Made in the read, a text of a
		// header's length was two strings of 16 KB a read, and how much they cost moved with the collector's state:
		// this ratio of the addr-spec's comment was 3.3 under one gen0 budget and 9.7 under another.
		var shorter = text(Header / 8);
		var longer  = text(Header);

		// A short one first, to compile the path: quick even where the grammar is wrong.
		Assert.False(refuse(text(4)));

		// One read at a header's length, abandoned if it outstays the budget. The timed reads come
		// after it, because on a cubic reader even a quarter of the length is seconds a read.
		var read  = Task.Run(() => refuse(longer), TestContext.Current.CancellationToken);
		var spent = Task.Delay(Budget, TestContext.Current.CancellationToken);

		Assert.True(
			await Task.WhenAny(read, spent) == read,
			$"{shape}: a refusal after a run of {Header:N0} characters had not finished in {Budget.TotalSeconds:F1} s. " +
			$"A run that hands characters back where nothing after it can take one costs a read of the field " +
			$"for every character; make it atomic, as `{{ [' ' | '\\t']* }}` or `{{ slots: ParameterSlot* }}`.");

		// Eight times the run is eight times the work when the reading is linear, and sixty-four
		// times when it is quadratic. The shorter is read again after the longer: its first reads
		// can be in code the tiered compiler has not finished with, which would flatten the ratio.
		Assert.False(refuse(shorter));
		Assert.False(refuse(longer));

		// Each timing covers at least the clock's floor of work, the two sizes alternate, and a ratio over the bound is measured again.
		var reading = ScalingClock.Settle(() => refuse(shorter), () => refuse(longer), 24);

		TestContext.Current.TestOutputHelper?.WriteLine($"{shape}: {reading.Shorter:F0} µs, {reading.Longer:F0} µs, ratios {reading.Readings}");

		if (reading.Within)
			return;

		// Over the bound in every attempt: read the same eight times at twice both lengths. A reading that is not linear
		// is not linear there either, and sixty-four times is past the bound at any length; what one length happens to
		// straddle on one machine is not at the next. A CI runner once read the addr-spec's comment eight times as long
		// in 26 times the time, 2 µs against 57, in all three attempts, where this machine reads it in 7 to 10 times.
		var twice     = text(Header / 4);
		var twiceLong = text(2 * Header);

		Assert.False(refuse(twice));
		Assert.False(refuse(twiceLong));

		var again = ScalingClock.Settle(() => refuse(twice), () => refuse(twiceLong), 24);

		TestContext.Current.TestOutputHelper?.WriteLine($"{shape}, at twice the lengths: {again.Shorter:F0} µs, {again.Longer:F0} µs, ratios {again.Readings}");
		Assert.True(
			again.Within,
			$"{shape}: eight times the run took {reading.Ratio:F1} times as long " +
			$"({reading.Shorter:F0} µs against {reading.Longer:F0} µs; attempts: {reading.Readings}), " +
			$"and {again.Ratio:F1} times at twice the lengths ({again.Shorter:F0} µs against {again.Longer:F0} µs; attempts: {again.Readings}).");
	}

	/// <summary>Comments nested as deep as a large header allows, read at all and refused.</summary>
	/// <remarks>
	/// A comment holds comments, and a seal around the group that holds the nested one spends the ways back
	/// of every level below again at each level above: quadratic in the depth, where reading it is linear.
	/// The depths are four and thirty-two thousand, as at the shorter one the cost of a read is still mostly
	/// what does not grow with it.
	/// </remarks>
	[Theory]
	[InlineData("an address list of nested comments")]
	[InlineData("an address list of nested comments, one left open")]
	[InlineData("a mailbox in angle brackets after nested comments")]
	public async Task A_read_of_nested_comments_is_linear_in_the_depth(string shape)
	{
		(Func<int, string> Text, Func<string, bool> Read) nested = shape switch
		{
			"an address list of nested comments"                => (static depth => new string('(', depth) + "a" + new string(')', depth) + "@b", static input => EmailAddress.TryParseList(input, out _)),
			"an address list of nested comments, one left open" => (static depth => "x@y" + new string('(', depth) + "a" + new string(')', depth - 1), static input => EmailAddress.TryParseList(input, out _)),
			"a mailbox in angle brackets after nested comments" => (static depth => "<" + new string('(', depth) + "a" + new string(')', depth) + "@b>", static input => EmailAddress.Mailbox.TryParse(input, out _)),
			_ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null),
		};

		var (text, read) = nested;

		const int Deep = 32_000;

		// Made once, outside every timing, as in A_refusal_after_a_long_run_is_linear_in_it: at the deeper one the text
		// is past the large object heap's threshold, and making it a read would time the collector with the reader.
		var shallow = text(Deep / 8);
		var deep    = text(Deep);

		read(text(4));

		var done  = Task.Run(() => read(deep), TestContext.Current.CancellationToken);
		var spent = Task.Delay(Budget, TestContext.Current.CancellationToken);

		Assert.True(
			await Task.WhenAny(done, spent) == done,
			$"{shape}: a read {Deep:N0} comments deep had not finished in {Budget.TotalSeconds:F1} s. " +
			$"A seal around a group that holds the nested comment spends every level below again; seal the text " +
			$"between the comments instead.");

		// Each timing covers at least the clock's floor of work, the two depths alternate, and a ratio over the bound is
		// measured again: at a quarter of the depth a read is some hundreds of microseconds, where a single timing of one is noise.
		var reading = ScalingClock.Settle(() => read(shallow), () => read(deep), 24);

		TestContext.Current.TestOutputHelper?.WriteLine($"{shape}: {reading.Shorter:F0} µs, {reading.Longer:F0} µs, ratios {reading.Readings}");

		Assert.True(
			reading.Within,
			$"{shape}: eight times as deep took {reading.Ratio:F1} times as long " +
			$"({reading.Shorter:F0} µs against {reading.Longer:F0} µs; attempts: {reading.Readings}).");
	}

	/// <summary>How a shape's text is made at a length, and how it is read.</summary>
	static (Func<int, string> Text, Func<string, bool> Read) Reader(string shape)
	{
		var cut = ((char)1).ToString();

		return shape switch
		{
			"a media type with spaces between two parameters" => (length => "text/html; a=1;" + new string(' ', length) + ";b=\"x\"" + cut, static text => MediaType.TryParse(text, out _)),
			"an Accept field with spaces after a parameter"   => (length => "text/html;" + new string(' ', length) + ",q=0.5, text/x" + cut, static text => MediaRange.TryParseAccept(text, out _)),
			"a Forwarded field that begins with spaces"       => (length => new string(' ', length) + cut + "for=192.0.2.1;proto=https, for=x", static text => ForwardedElement.TryParseField(text, out _)),
			"a Link field with spaces after a parameter name" => (length => "<https://x/1>; rel" + new string(' ', length) + "=\"next\"; a=b, <https://y>" + cut, static text => WebLink.TryParseField(text, out _)),
			"a Structured Field item that is a long token"    => (length => new string('a', length) + cut, static text => StructuredField.TryParseItem(text, out _)),
			"a Structured Field dictionary with a long key"   => (length => new string('a', length) + cut, static text => StructuredField.TryParseDictionary(text, out _)),

			"a media type with many empty parameters"                    => (length => "a/b;" + new string(';', length) + cut, static text => MediaType.TryParse(text, out _)),
			"a media type with many empty parameters, explained"         => (length => "a/b;" + new string(';', length) + cut, static text => Explained(() => MediaType.Parse(text))),
			"an Accept field with many empty parameters"                 => (length => "a/b;" + new string(';', length) + "@", static text => MediaRange.TryParseAccept(text, out _)),
			"an Accept field with many empty parameters, explained"      => (length => "a/b;" + new string(';', length) + "@", static text => Explained(() => MediaRange.ParseAccept(text))),
			"an Accept field with many parameters"                       => (length => "a/b;" + Copies(";a=1", length) + cut, static text => MediaRange.TryParseAccept(text, out _)),
			"an Accept field with many parameters, explained"            => (length => "a/b;" + Copies(";a=1", length) + cut, static text => Explained(() => MediaRange.ParseAccept(text))),
			"a Link field with many parameters"                          => (length => "<a>;" + Copies("a;", length) + cut, static text => WebLink.TryParseField(text, out _)),
			"a Link field with many parameters, explained"               => (length => "<a>;" + Copies("a;", length) + cut, static text => Explained(() => WebLink.ParseField(text))),
			"a Forwarded field with a name written again and again"     => (length => "a=1," + Copies("a=1;", length) + cut, static text => ForwardedElement.TryParseField(text, out _)),
			"a Forwarded field with a name written again and again, explained" => (length => "a=1," + Copies("a=1;", length) + cut, static text => Explained(() => ForwardedElement.ParseField(text))),
			"a Content-Disposition field with a name written again and again" => (length => "inline" + Copies(";a=1", length) + cut, static text => ContentDisposition.TryParse(text, out _)),
			"a Content-Disposition field with a name written again and again, explained" => (length => "inline" + Copies(";a=1", length) + cut, static text => Explained(() => ContentDisposition.Parse(text))),
			"a Structured Field dictionary with many members"            => (length => Copies("x,", length) + cut, static text => StructuredField.TryParseDictionary(text, out _)),
			"a Structured Field dictionary with many members, explained" => (length => Copies("x,", length) + cut, static text => Explained(() => StructuredField.ParseDictionary(text))),
			"an address list with an unclosed comment"                   => (length => "(" + new string('a', length) + cut, static text => EmailAddress.TryParseList(text, out _)),
			"an address list with an unclosed comment of quoted pairs"   => (length => "(" + Copies("\\a", length) + cut, static text => EmailAddress.TryParseList(text, out _)),
			"a mailbox with an unclosed quoted string"                   => (length => "\"" + Copies("x,", length) + cut, static text => EmailAddress.Mailbox.TryParseStrict(text, out _)),
			"an addr-spec with an unclosed comment"                      => (length => "(" + new string('a', length) + cut, static text => AddrSpec.TryParse(text, out _)),
			"an addr-spec with an unclosed domain literal"               => (length => "a@[" + new string('a', length) + cut, static text => AddrSpec.TryParse(text, out _)),
			"a mailbox list of null members"                             => (length => new string(',', length) + cut, static text => EmailAddress.TryParseMailboxList(text, out _)),
			"a group of null members"                                    => (length => "a:" + new string(',', length) + cut, static text => EmailAddress.TryParseList(text, out _)),
			_ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null),
		};
	}

	/// <summary>A text of the given length, the piece repeated.</summary>
	static string Copies(string piece, int length)
	{
		var text = new StringBuilder(length + piece.Length);

		while (text.Length < length)
			text.Append(piece);

		return text.ToString();
	}

	/// <summary>Whether a Parse accepted, where its refusal is a message that says where and why.</summary>
	static bool Explained(Action parse)
	{
		try
		{
			parse();

			return true;
		}
		catch (FormatException)
		{
			return false;
		}
	}
}
