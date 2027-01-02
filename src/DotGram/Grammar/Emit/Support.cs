using System;
using System.Collections.Generic;
using System.Text;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The support library a generated parser carries, as text.
/// </summary>
/// <remarks>
/// <para>
/// This is the one thing .Gram ships that is not a parser: the handful of types every
/// generated file needs — what a publication answers with, what a failure records, what a
/// streamed parse reads through. There is no runtime package (docs/syntax.md §6.2), so
/// they are emitted into the consumer's own compilation, and every rule about that
/// applies here and almost nowhere else in the emitter: `internal` or nested, `global::`
/// on everything, and no language feature the consumer's compiler might not have.
/// </para>
/// <para>
/// Kept apart from the code that decides <i>which</i> of them a grammar needs, because
/// they are a different kind of thing: this file is read as C# that will exist, the
/// emitter is read as C# that writes it.
/// </para>
/// </remarks>
static partial class CSharpEmitter
{
	/// <summary>What a publication answers with. The name a rule may not take.</summary>
	internal const string MatchType = "Match";

	/// <summary>What a streamed parse reads through. The name a rule may not take.</summary>
	internal const string WindowType = "Window_DotGram";

	/// <summary>
	/// What tells "the input ran out" from "this does not match", for a windowed parse.
	/// </summary>
	/// <remarks>
	/// Carried only where something reads through a window. A rule that wanted one more
	/// character fails at the position that character would have gone in, which over a
	/// window is before the end of what is held — indistinguishable, without this, from an
	/// element that genuinely broke there.
	/// </remarks>
	// Why EmitLookahead's `failure.Looking++` ... `--` needs no finally, checked once:
	// - a refusal inside the look is an ordinary return of -1, so the `--` runs;
	// - an exception skips it and ends the parse: the one catch of a reading's exception
	//   (Deep_DotGram.Run) only stores it, and Deepen rethrows it after the join;
	// - a Failure is a local of each entry and lives in that parse's reader, never in a
	//   spare or a field that outlives the call;
	// - deepening carries `failure` to the new thread and back, count included.
	const string SeamingField = """

			/// <summary>
			/// How many readings of the trivia the reading is inside. A rule both the trivia and the
			/// grammar call records a refusal as the call stands: inside the trivia only where the
			/// input ran out (§7.5), where the grammar called it as any rule.
			/// </summary>
			{{suppress:Seaming}}
			public int Seaming;
			{{restore:Seaming}}
		""";

	const string LookingField = """

			/// <summary>
			/// How many lookaheads the reading is inside. A refusal there is not the parse's —
			/// the look is read and given back whatever it says — so a reader records none
			/// while this is above zero, as the engine records none inside its own lookahead.
			/// </summary>
			{{suppress:Looking}}
			public int Looking;
			{{restore:Looking}}
		""";

	/// <summary>
	/// The field a reader by methods holding a positive look carries beside <see cref="LookingField"/>,
	/// which its refusals write inside a look (Refuse_DotGram's <c>looked</c> region).
	/// </summary>
	const string LookedField = """

			/// <summary>
			/// One past the furthest place a refusal inside the lookahead being read stood, or zero: a
			/// positive look refused where this is past the end of the input ran out, and is starved
			/// where it began (§7.5). Each look puts it back as it found it.
			/// </summary>
			public int Looked;
		""";

	const string QuietField = """

			/// <summary>
			/// Whether nothing reads what this failure would record, so nothing is recorded: a
			/// `find` trying each start, the lexer measuring or valuing a token again.
			/// </summary>
			{{suppress:Quiet}}
			public bool Quiet;
			{{restore:Quiet}}
		""";

	const string UnaskedField = """

			/// <summary>
			/// Whether nothing reads what this reading would build: the second reading of a refused
			/// input, made for what the refusal says. A reader that builds as it reads then builds
			/// only what a guard asks for, its first reading having built the accepted prefix and
			/// thrown it away; the tape builds nothing while it reads in any case.
			/// </summary>
			{{suppress:Unasked}}
			public bool Unasked;
			{{restore:Unasked}}
		""";

	/// <summary>
	/// The limits a parse began with, carried on its failure from the first reading of the input to
	/// every reading of it after (the second reading of a refused input among them), so that the
	/// whole parse is held to one set of limits however often they are set while it runs.
	/// </summary>
	const string LimitsField = """

			/// <summary>
			/// The limits this parse began with: the call's own where it was handed some, and otherwise
			/// taken from the class's <c>Limits</c> by the first reading that needs them; handed on with
			/// the failure to every reading after it.
			/// </summary>
			public ParserLimits? Limits;
		""";

	const string DoorsField = """

			/// <summary>
			/// Below this place a turn behind a shut door is not tried: how far the quiet reading
			/// got, handed to the reading that records after it. A turn tried there refuses where
			/// it stands, and the record of a refusal below the furthest one is wiped when the
			/// furthest moves on, so what is said at the end is the same; above it the turn is
			/// tried, since the reading that records may get further than the quiet one did.
			/// The quiet reading gives back nothing a rule read in place recorded where it matched;
			/// it cannot get further than the reading that records (what a call gave back lies
			/// inside its span, and the reading goes on from the end of it), but where it did, the
			/// recording reading is made again with this where the quiet one ended. Zero where
			/// there was no quiet reading: every turn is tried.
			/// </summary>
			{{suppress:Doors}}
			public int Doors;
			{{restore:Doors}}
		""";

	const string StarvedField = """

			/// <summary>Whether the match stopped because the input did, not because it did not match.</summary>
			public bool Starved;
		""";

	/// <summary>
	/// How much of a reader a window holds before it has to grow.
	/// </summary>
	/// <remarks>
	/// A page. Small enough that a short input costs one allocation of no consequence,
	/// large enough that a line-oriented feed never grows it — and where an element is
	/// longer than this, growing is what the retention analysis promised would be
	/// bounded, not what it promised would not happen.
	/// </remarks>
	const int WindowSize = 4096;

	/// <summary>
	/// A reader read through a buffer that is reused, and the reason streaming works at
	/// all.
	/// </summary>
	/// <remarks>
	/// <para>
	/// §6.3 fixes what has to be held: a call reaches back not at all and a rule reaches
	/// back exactly as far as it has consumed, so what the window must keep is the extent
	/// of the outermost rule still in progress. Everything before where the parse is now
	/// can be dropped, and this drops it — by moving what is left to the front of the same
	/// buffer, so a feed of a million records reads through one array.
	/// </para>
	/// <para>
	/// It is not a line reader, deliberately. The retention analysis measures in lines
	/// because that is what bounds a feed, but nothing here knows what a line is: two
	/// records may share one, one record may span three, and a grammar with no line
	/// terminators anywhere streams exactly as well. What the window answers is "how much
	/// can still be seen", which is the only question the machine asks of it.
	/// </para>
	/// <para>
	/// Growing rather than failing when an element does not fit: the analysis has already
	/// refused the grammars whose elements are unbounded (§6.3), so a grow here is a long
	/// record rather than a runaway.
	/// </para>
	/// </remarks>
	/// <summary>What a sequence of lines is read through. The name a rule may not take.</summary>
	internal const string LinesType = "Lines_DotGram";

	/// <summary>
	/// A sequence of lines, read as though it were a file.
	/// </summary>
	/// <remarks>
	/// <para>
	/// §6.3 lists <c>IEnumerable&lt;string&gt;</c> beside <c>TextReader</c>, and this is
	/// the whole of the difference between them: a reader carries its terminators and a
	/// sequence of lines has had them taken off. So they are put back, as <c>\n</c>, and
	/// everything downstream is the reader case unchanged.
	/// </para>
	/// <para>
	/// Which terminator is a decision and not a detail. <c>\n</c> because a grammar's
	/// <c>eol</c> matches it, because it is what the lines came from more often than not,
	/// and because the alternative — putting back what was taken off — is not knowable:
	/// the sequence does not say, and <c>File.ReadLines</c> would not tell it.
	/// </para>
	/// </remarks>
	internal const string LinesClass = """
		/// <summary>A sequence of lines, read as though it were a file.</summary>
		sealed class Lines_DotGram : global::System.IO.TextReader
		{
			private readonly global::System.Collections.Generic.IEnumerator<string> _lines;

			private string _line = "";
			private int    _at;
			private bool   _ending;
			private bool   _ended;
			private bool   _disposed;

			public Lines_DotGram(global::System.Collections.Generic.IEnumerable<string> lines)
			{
				_lines = lines.GetEnumerator();
			}

			public override int Read(char[] buffer, int index, int count)
			{
				var written = 0;

				while (written < count)
				{
					if (_at < _line.Length)
					{
						var taking = global::System.Math.Min(count - written, _line.Length - _at);

						_line.CopyTo(_at, buffer, index + written, taking);

						_at     += taking;
						written += taking;
					}
					else if (_ending)
					{
						buffer[index + written] = '\n';

						_ending = false;
						written++;
					}
					else if (!Next())
						break;
				}

				return written;
			}

			/// <summary>
			/// The next line, its terminator owed and written once the line has been read:
			/// the line is copied out of the string the sequence gave, never into a new one.
			/// </summary>
			private bool Next()
			{
				if (_ended)
					return false;

				if (!_lines.MoveNext())
				{
					_ended = true;

					return false;
				}

				_line   = _lines.Current ?? "";
				_at     = 0;
				_ending = true;

				return true;
			}

			protected override void Dispose(bool disposing)
			{
				if (disposing && !_disposed)
				{
					_disposed = true;
					_lines.Dispose();
				}

				base.Dispose(disposing);
			}
		}
		""";

	internal const string WindowClass = """
		/// <summary>A reader, read through a buffer that is reused.</summary>
		sealed class Window_DotGram
		{
			private readonly global::System.IO.TextReader _input;

			private char[] _buffer;
			private int    _filled;
			private long   _offset;
			private bool   _ended;

			/// <summary>Line terminators dropped with what the window no longer holds.</summary>
			private int _lines;

			/// <summary>Where the last of them was, or -1 when none has been dropped.</summary>
			private long _break = -1;

			/// <summary>Whether the last character dropped was a <c>\r</c>, which a <c>\n</c> held next closes.</summary>
			private bool _droppedCr;

			/// <summary>
			/// Whether a line ends at a character held: as <c>eol</c> ends one, at <c>\r\n</c>,
			/// <c>\n</c> or <c>\r</c>, a <c>\r\n</c> counted once at its <c>\r</c> — the two
			/// halves may be either side of a refill.
			/// </summary>
			private bool Ends(int at)
			{
				var c = _buffer[at];

				return c == '\r' || c == '\n' && !(at > 0 ? _buffer[at - 1] == '\r' : _droppedCr);
			}

			public Window_DotGram(global::System.IO.TextReader input, int capacity)
			{
				_input  = input;
				_buffer = new char[capacity];
			}

			/// <summary>How much of the input the window is holding.</summary>
			public int Length
			{
				get { return _filled; }
			}

			/// <summary>Whether the reader has been read to its end.</summary>
			public bool Ended
			{
				get { return _ended; }
			}

			/// <summary>Where the window begins in the whole input.</summary>
			public long Offset
			{
				get { return _offset; }
			}

			/// <summary>
			/// The furthest place in the whole input a reading of a part was refused at, which is where a
			/// streamed refusal is said, as a string's is: a part that fell short of it is not what went wrong.
			/// </summary>
			public long Furthest;

			/// <summary>What was wanted there (Failure.Expected), or null.</summary>
			public string[]? Said;

			/// <summary>The sets that tied there (Failure.ExpectedMore), or null.</summary>
			public global::System.Collections.Generic.List<string[]>? Tied;

			/// <summary>Whether <c>Tied</c> is the window's own, and not the list of the reading that was refused there.</summary>
			private bool _ownsTied;

			/// <summary>A refusal held back until the next one is heard (Defer), or -1 where none is.</summary>
			private long _deferredAt = -1;

			private string[]? _deferredSaid;

			private global::System.Collections.Generic.List<string[]>? _deferredTied;

			/// <summary>
			/// A refusal heard after the next one, which a string reads before it: what follows a repetition,
			/// asked before its element is read.
			/// </summary>
			public void Defer(long at, string[]? expected, global::System.Collections.Generic.List<string[]>? more)
			{
				_deferredAt   = at;
				_deferredSaid = expected;
				_deferredTied = more;
			}

			/// <summary>
			/// A reading's refusal, at a place in the whole input: kept where it is further than any so far,
			/// and where it is as far, what it wanted kept beside what was wanted there before — so that the
			/// refusal a stream says is the one the reading of the whole input records.
			/// </summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			public void Heard(long at, string[]? expected, global::System.Collections.Generic.List<string[]>? more)
			{
				// What every element read in turn meets: a refusal further than any before, nothing held back.
				if (at > Furthest && _deferredAt < 0)
				{
					Furthest  = at;
					Said      = expected;
					Tied      = more;
					_ownsTied = false;

					return;
				}

				Heard(at, expected, more, true);
			}

			private void Heard(long at, string[]? expected, global::System.Collections.Generic.List<string[]>? more, bool deferred)
			{
				if (deferred && _deferredAt >= 0)
				{
					var held = _deferredAt;

					_deferredAt = -1;

					Heard(at, expected, more, false);
					Heard(held, _deferredSaid, _deferredTied, false);

					return;
				}

				if (at > Furthest)
				{
					// The reading's own list, which nothing touches once the reading is over: a reading that
					// goes on past it hands no copy over.
					Furthest  = at;
					Said      = expected;
					Tied      = more;
					_ownsTied = false;

					return;
				}

				if (at < Furthest)
					return;

				// Said first, then what tied: a set heard here later goes after all of them.
				if (Said == null && (Tied == null || Tied.Count == 0))
				{
					Said = expected;
					expected = null;
				}

				if (expected == null && (more == null || more.Count == 0))
					return;

				// The window's own list, never a reading's: the sets of the readings refused here, one after another.
				var kept = _ownsTied && Tied != null
					? Tied
					: Tied == null ? new global::System.Collections.Generic.List<string[]>() : new global::System.Collections.Generic.List<string[]>(Tied);

				if (expected != null)
					kept.Add(expected);

				if (more != null)
					kept.AddRange(more);

				Tied      = kept;
				_ownsTied = true;
			}
			// <origin>

			/// <summary>
			/// A place in the whole input, as the <c>int</c> it is told in: a located value's span, a
			/// guard's, a recovery's or a mark's.
			/// </summary>
			/// <remarks>
			/// Asked where a place is told and not of the window, so that a long input is read as far
			/// as it tells no place past the range. Saying so there is better than telling a place
			/// that has wrapped round to a negative one.
			/// </remarks>
			public static int Placed(long at)
			{
				if (at > int.MaxValue)
					throw new global::System.InvalidOperationException(
						"A place in the input is told as an int, and this one is past " +
						"2,147,483,647 characters (int.MaxValue): read the input in parts, or locate nothing that far in.");

				return (int)at;
			}
			// </origin>

			/// <summary>
			/// What the window holds.
			/// </summary>
			/// <remarks>
			/// Called where it is passed and never kept in a local: a span cannot live in
			/// an iterator's state, and every published streaming method is an iterator.
			/// </remarks>
			public global::System.ReadOnlySpan<char> Span()
			{
				return new global::System.ReadOnlySpan<char>(_buffer, 0, _filled);
			}

			/// <summary>A stretch of the window, as a string.</summary>
			public string Text(int from, int length)
			{
				return new string(_buffer, from, length);
			}

			/// <summary>
			/// Which line of the whole input a position in the window is on, from 1.
			/// </summary>
			/// <remarks>
			/// The window's own contents plus what was dropped before it. Counting only
			/// what is held would restart the numbering every time the buffer moved.
			/// </remarks>
			public int LineAt(int position)
			{
				var line = _lines + 1;

				for (var at = 0; at < position; at++)
					if (Ends(at))
						line++;

				return line;
			}

			/// <summary>How far into its line a position is, from 1.</summary>
			public int ColumnAt(int position)
			{
				var start = -1;

				for (var at = 0; at < position; at++)
					if (_buffer[at] == '\n' || _buffer[at] == '\r')
						start = at;

				// The line began before the window did, so the length of what is held is
				// only part of the answer and the rest is where the last dropped
				// terminator was.
				return start < 0
					? (int)(_offset + position - _break)
					: position - start;
			}

			/// <summary>
			/// Reads more of the input, dropping what is before <paramref name="from"/> to
			/// make room for it and moving <paramref name="from"/> with what is kept.
			/// </summary>
			/// <returns>Whether anything new arrived.</returns>
			public bool Extend(ref int from)
			{
				if (_ended)
					return false;

				// <behind>
				// A reading looks back one character from where it begins, at the end of a word
				// before a word literal (wordboundary, §4.6), so the character before `from` is
				// kept with it: dropped, a word's end would read as the start of the input.
				var kept = from > 0 ? 1 : 0;

				from -= kept;

				// </behind>
				// Room is made by dropping what is behind `from` first, and the buffer only
				// grows when there is nothing behind it to drop — an element genuinely
				// larger than the window. Growing while a prefix was still droppable made
				// the buffer double every time an element straddled the end of it, so a
				// long feed ended up holding most of itself.
				if (from > 0)
				{
					// What is about to be dropped is where a line number comes from, so it
					// is counted on the way out. Without this a position past the first
					// window would be reported as a line near the top of the file.
					for (var at = 0; at < from; at++)
					{
						if (Ends(at))
							_lines++;

						if (_buffer[at] == '\n' || _buffer[at] == '\r')
							_break = _offset + at;
					}

					_droppedCr = _buffer[from - 1] == '\r';

					global::System.Array.Copy(_buffer, from, _buffer, 0, _filled - from);

					_filled -= from;
					_offset += from;
					from     = 0;
				}
				else if (_filled == _buffer.Length)
				{
					var grown = new char[_buffer.Length * 2];

					global::System.Array.Copy(_buffer, 0, grown, 0, _filled);

					_buffer = grown;
				}

				// <behind>
				from += kept;

				// </behind>
				var read = _input.Read(_buffer, _filled, _buffer.Length - _filled);

				if (read <= 0)
				{
					_ended = true;

					return false;
				}

				_filled += read;

				return true;
			}
		}
		""";

	/// <summary>
	/// One answer from a publication: what was recognized, or why nothing was.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Unconstrained, because a rule may declare itself <c>: @int</c>. <c>Value</c> is
	/// therefore <c>T</c> and not <c>T?</c> — an unconstrained <c>T?</c> needs a language
	/// version this generator may not assume — and <c>IsSuccess</c> is what says whether
	/// there is one. On a failure it is <c>default</c>.
	/// </para>
	/// <para>
	/// One type for the whole grammar rather than one per rule: only the value differs,
	/// and a per-rule copy of the same four members would be noise in every generated
	/// file.
	/// </para>
	/// </remarks>
	/// <summary>
	/// Emitted into a host whose grammar names it — a rule of that type, or a construction
	/// asking for <c>parserSpan</c>. <c>{{access}}</c> is what the generated part says of who may
	/// see it (<see cref="SourceSpanOf"/>).
	/// </summary>
	static readonly string SourceSpanStruct = PublicDocs.Linked("""
		/// <summary>
		/// Half-open range of the input: [Start, End).
		/// </summary>
		/// <remarks>
		/// <para>
		/// What a capture of type <c>SourceSpan</c> comes back as, and what a
		/// <c>recover</c> factory asking for <c>parserSpan</c> is handed (<see href="{{docs:syntax.md#82-recover--a-repetition-that-survives-a-bad-element}}">docs/syntax.md §8.2</see>).
		/// Two integers rather than the text between them: the text is already in the
		/// caller's hands, and cutting a string out of it is the one allocation a parse
		/// cannot avoid on the caller's behalf.
		/// </para>
		/// <para>
		/// Ours rather than <c>System.Range</c>, because a consumer building for an older
		/// framework very likely polyfills that one and two definitions of it in a
		/// compilation is an error. Nested in the host class rather than put in a namespace,
		/// because a type in a namespace has to be internal for two assemblies not to
		/// collide over it — and internal is what a public method may not return. Here the
		/// name belongs to the host, so neither is a problem.
		/// </para>
		/// <para>
		/// It says where, not when. A span outlives nothing: read it against the same text
		/// that was parsed, and against nothing else.
		/// </para>
		/// </remarks>
		{{access}}readonly partial struct SourceSpan
		{
			/// <summary>A span of <paramref name="length"/> items beginning at <paramref name="start"/>.</summary>
			public SourceSpan(int start, int length)
			{
				Start  = start;
				Length = length;
			}

			/// <summary>Where it begins.</summary>
			public int Start { get; }

			/// <summary>How much of the input it covers.</summary>
			public int Length { get; }

			/// <summary>One past the last item, so an empty span has End equal to Start.</summary>
			public int End { get { return Start + Length; } }

			/// <summary>The text it covers, taken from the text it was measured against.</summary>
			public global::System.ReadOnlySpan<char> On(global::System.ReadOnlySpan<char> text)
			{
				return text.Slice(Start, Length);
			}

			/// <summary>Where it begins and one past where it ends, as <c>[start..end)</c>.</summary>
			public override string ToString() { return "[" + Start + ".." + End + ")"; }
		}
		""");

	/// <summary>The name a rule may not take, like <see cref="MatchType"/>.</summary>
	internal const string OutcomeType = "Outcome";

	/// <summary>
	/// What kind of answer a publication gave (§7.5).
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>IsSuccess</c> answers the question most callers ask and stays what it was; this
	/// answers the one the two failures differ on. Both are exact: a match either
	/// happened or did not, and a failure either ran out of input or met input that did
	/// not fit — the same test the wrapper already chooses its message by, which is the
	/// point. A windowed read asks the window instead, where the input may go on past
	/// what is held.
	/// </para>
	/// <para>
	/// §7.5 also names <c>Error</c> — a failure past a commit point (§8.2). It is not
	/// here, and deliberately: the arena does not keep "the furthest failure stands past
	/// a commit that still holds", and a flag set where a commit happens would call an
	/// abandoned alternative's commit an error. An outcome that is sometimes wrong is
	/// worse than one the caller has to ask about, so this says only what it knows (see
	/// docs/internal/next.md).
	/// </para>
	/// </remarks>
	/// <summary>
	/// The limits a reading holds a parse to, which the caller may change while the program runs: a static
	/// property on the reading's class and the immutable value it holds, defaulting to what <c>[Gram]</c> said.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A class of each reading's own, as <c>Match&lt;T&gt;</c> is, because no assembly is shared for one
	/// type to live in: nested in the host it is <c>public</c> and named by the host, so it can be what a
	/// public property hands out and two of them cannot collide.
	/// </para>
	/// <para>
	/// Immutable and swapped whole, so that a reading reads it once, as it begins, and is held to one
	/// consistent set of limits however often another thread sets them. No public constructor: a limit
	/// added later is a member added, not a signature changed. A field nobody set is <c>null</c> and
	/// reads as the default, so that the class costs no static initializer.
	/// </para>
	/// <para>
	/// <c>MaxBufferedInputLength</c> only where a reading holds its input in a buffer
	/// (<paramref name="buffered"/>): a reading of a whole string or array has nothing for it to limit,
	/// and a member that does nothing is one a caller sets and trusts in vain.
	/// </para>
	/// <para>
	/// <c>MaxDepth</c> only where the author asked for the count (<paramref name="depth"/>): a reader
	/// compiled without it has nothing to hold the member to, and the class of a grammar that did not ask
	/// is written as it always was.
	/// </para>
	/// </remarks>
	/// <param name="depth">The default of <c>MaxDepth</c> where the readings count it; null where they do not.</param>
	internal static string LimitsSupport(int maxRetained, int stacks, bool buffered, int? depth)
	{
		var text = buffered
			? LimitsTemplate.Replace("{{b}}", "").Replace("{{/b}}", "").Replace("{{pad}}", "        ")
			: System.Text.RegularExpressions.Regex.Replace(LimitsTemplate, @"\{\{b\}\}.*?\{\{/b\}\}", "", System.Text.RegularExpressions.RegexOptions.Singleline).Replace("{{pad}}", "");

		text = depth is not null
			? text.Replace("{{d}}", "").Replace("{{/d}}", "").Replace("{{depthPad}}", buffered ? "              " : "      ")
			: System.Text.RegularExpressions.Regex.Replace(text, @"\{\{d\}\}.*?\{\{/d\}\}", "", System.Text.RegularExpressions.RegexOptions.Singleline);

		return text
			.Replace("{{maxRetained}}", maxRetained.ToString(System.Globalization.CultureInfo.InvariantCulture))
			.Replace("{{stacks}}", stacks.ToString(System.Globalization.CultureInfo.InvariantCulture))
			.Replace("{{depth}}", (depth ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture));
	}

	/// <summary>
	/// What <see cref="LimitsSupport"/> fills in: what stands between <c>{{b}}</c> and <c>{{/b}}</c> is
	/// written only for a buffered reading, and <c>{{pad}}</c> aligns what follows it with the member
	/// only that one has; what stands between <c>{{d}}</c> and <c>{{/d}}</c> only where the depth is
	/// counted, <c>{{depthPad}}</c> aligning it.
	/// </summary>
	const string LimitsTemplate = """
		/// <summary>
		/// The limits every parse of this grammar holds its input to; <see cref="ParserLimits.Default"/>
		/// until set.
		/// </summary>
		/// <remarks>
		/// Read once, as a parse begins: setting it swaps the whole value at once, so a parse already
		/// running keeps the limits it began with and one begun later reads the new ones.{{b}} A call's own
		/// <c>maxBufferedInputLength</c> overrides <see cref="ParserLimits.MaxBufferedInputLength"/> for that call.{{/b}}
		/// </remarks>
		/// <exception cref="global::System.ArgumentNullException">Set to <c>null</c>.</exception>
		public static ParserLimits Limits
		{
			get
			{
				return global::System.Threading.Volatile.Read(ref limits_DotGram) ?? ParserLimits.Default;
			}
			set
			{
				global::System.Threading.Volatile.Write(ref limits_DotGram, value ?? throw new global::System.ArgumentNullException(nameof(value)));
			}
		}

		static ParserLimits? limits_DotGram;

		/// <summary>
		/// What a parse of this grammar may take of untrusted input: an immutable value, changed by
		/// making another with one of the <c>With</c> methods and setting <see cref="Limits"/> to it.
		/// </summary>
		public sealed class ParserLimits
		{
			/// <summary>The limits the grammar was generated with, which <c>[Gram]</c> wrote.</summary>
			public static ParserLimits Default { get; } = new ParserLimits({{b}}{{maxRetained}}, {{/b}}{{stacks}}{{d}}, {{depth}}{{/d}});

			ParserLimits({{b}}int maxBufferedInputLength, {{/b}}int maxExtraStacks{{d}}, int maxDepth{{/d}})
			{
				{{b}}MaxBufferedInputLength = maxBufferedInputLength;
				{{/b}}MaxExtraStacks{{pad}} = maxExtraStacks;{{d}}
				MaxDepth{{depthPad}} = maxDepth;{{/d}}
			}

			{{b}}/// <summary>
			/// The most input a buffered parse may hold at once, in characters or bytes, where the call
			/// passes no <c>maxBufferedInputLength</c>; past it the parse throws <c>IOException</c>.
			/// <c>int.MaxValue</c> is no limit.
			/// </summary>
			public int MaxBufferedInputLength { get; }

			{{/b}}/// <summary>
			/// How many stacks one parse may take beyond the one it began on, on deep nesting; past that
			/// many it throws <c>InsufficientExecutionStackException</c>. Zero is none at all;
			/// <c>int.MaxValue</c> is no limit.
			/// </summary>
			public int MaxExtraStacks { get; }{{d}}

			/// <summary>
			/// How deep one parse may nest: how many calls back into a rule it is still reading may be open at
			/// once — a bracket, a parenthesis, a prefix operator is one. The call that would be one more throws
			/// <c>InsufficientExecutionStackException</c> before it is made. <c>int.MaxValue</c> is no limit.
			/// </summary>
			public int MaxDepth { get; }{{/d}}{{b}}

			/// <summary>These limits with <see cref="MaxBufferedInputLength"/> changed.</summary>
			/// <exception cref="global::System.ArgumentOutOfRangeException"><paramref name="value"/> is zero or negative.</exception>
			public ParserLimits WithMaxBufferedInputLength(int value)
			{
				if (value <= 0)
					throw new global::System.ArgumentOutOfRangeException(nameof(value));

				return new ParserLimits(value, MaxExtraStacks{{d}}, MaxDepth{{/d}});
			}{{/b}}

			/// <summary>These limits with <see cref="MaxExtraStacks"/> changed.</summary>
			/// <exception cref="global::System.ArgumentOutOfRangeException"><paramref name="value"/> is negative.</exception>
			public ParserLimits WithMaxExtraStacks(int value)
			{
				if (value < 0)
					throw new global::System.ArgumentOutOfRangeException(nameof(value));

				return new ParserLimits({{b}}MaxBufferedInputLength, {{/b}}value{{d}}, MaxDepth{{/d}});
			}{{d}}

			/// <summary>These limits with <see cref="MaxDepth"/> changed.</summary>
			/// <exception cref="global::System.ArgumentOutOfRangeException"><paramref name="value"/> is zero or negative.</exception>
			public ParserLimits WithMaxDepth(int value)
			{
				if (value <= 0)
					throw new global::System.ArgumentOutOfRangeException(nameof(value));

				return new ParserLimits({{b}}MaxBufferedInputLength, {{/b}}MaxExtraStacks, value);
			}{{/d}}
		}
		""";

	internal static readonly string OutcomeEnum = PublicDocs.Linked("""
		/// <summary>What kind of answer a publication gave (<see href="{{docs:syntax.md#75-recognition-outcomes}}">docs/syntax.md §7.5</see>).</summary>
		/// <remarks>
		/// <c>NoMatch</c> is zero, so that a <c>Match</c> nobody made — a <c>default</c> one, a field
		/// never set — is not a success.
		/// </remarks>
		public enum Outcome
		{
			/// <summary>The input was there and did not fit.</summary>
			NoMatch,

			/// <summary>The input matched, and <c>Value</c> holds what it built.</summary>
			Success,

			/// <summary>The input ran out where more was needed.</summary>
			Incomplete,
		}
		""");

	/// <summary>
	/// <see cref="MatchStruct"/>, and where the grammar decides locations per call
	/// (<paramref name="readingEnd"/>), where each reading stopped looking: what a located reading
	/// needs to say what follows its last token.
	/// </summary>
	internal static string MatchStructOf(bool readingEnd)
	{
		if (!readingEnd)
			return MatchStruct;

		var text = MatchStruct.Replace("\r\n", "\n");

		// The match's constructor is found by its assignment of `otherwise`, which the held refusal's
		// constructor does not repeat: its parameter is `said`.
		text = text.Replace(
			"\t\t_otherwise = otherwise;\n",
			"\t\t_otherwise = otherwise;\n\t\t_readingEnd = position + length;\n");

		return text.Replace("\tinternal static Match<T> Failed(", MatchReadingEnd.Replace("\r\n", "\n") + "\tinternal static Match<T> Failed(");
	}

	/// <summary>What <see cref="MatchStructOf"/> adds to a match.</summary>
	const string MatchReadingEnd = """
			/// <summary>
			/// Where the reading stopped looking: the end of the input for a whole reading, the
			/// end of the window for a reading inside one that read all of it, and the end of what
			/// was read for a reading from a position or one that stopped short in its window,
			/// neither of which looks further. What lies between the end of the value and this is
			/// the reading's own trailing text — trivia, and nothing else.
			/// </summary>
			public long ReadingEnd { get { return _readingEnd; } }

			private readonly long _readingEnd;

			private Match(T value, long position, int length, long readingEnd)
				: this(Outcome.Success, value, position, length, null, null, null)
			{
				_readingEnd = readingEnd;
			}

			internal static Match<T> Success(T value, long position, int length, long readingEnd)
			{
				return new Match<T>(value, position, length, readingEnd);
			}


		""";

	internal static readonly string MatchStruct = PublicDocs.Linked("""
		/// <summary>What a publication answers with: the value, or why there is none.</summary>
		public readonly struct Match<T>
		{
			/// <summary>What would have fit at the furthest position, or null.</summary>
			private readonly string[]? _expected;

			/// <summary>The arrays that tied with it, or null where none did: the reading's list copied out, its list going back to the thread (Handed_DotGram).</summary>
			private readonly string[][]? _tied;

			/// <summary>
			/// What <c>Error</c> says when nothing named what would have fit. A literal
			/// chosen where the match failed, so naming it costs nothing.
			/// </summary>
			private readonly string? _otherwise;

			private Match(
				Outcome outcome, T value, long position, int length,
				string[]? expected, string[][]? tied,
				string? otherwise)
			{
				Outcome    = outcome;
				Value      = value;
				Position   = position;
				Length     = length;
				_expected  = expected;
				_tied      = tied;
				_otherwise = otherwise;
			}

			/// <summary>Whether there is a value.</summary>
			public bool IsSuccess { get { return Outcome == Outcome.Success; } }

			/// <summary>
			/// Which kind of answer this is: the value, input that did not fit, or input
			/// that ran out (<see href="{{docs:syntax.md#75-recognition-outcomes}}">docs/syntax.md §7.5</see>).
			/// </summary>
			public Outcome Outcome { get; }

			/// <summary>What was recognized. Meaningless unless <c>IsSuccess</c>.</summary>
			public T Value { get; }

			/// <summary>
			/// Why nothing was recognized, or null.
			/// </summary>
			/// <remarks>
			/// Built where it is asked for rather than where the match failed, and built
			/// again on each ask. A caller that only wants to know whether the input
			/// matched pays for none of it, which is most callers and every one in a loop
			/// over input that is expected to fail sometimes.
			/// </remarks>
			public string? Error
			{
				get
				{
					if (IsSuccess)
						return null;

					var expected = _expected;

					if (_tied != null)
					{
						var total = expected == null ? 0 : expected.Length;

						foreach (var each in _tied)
							total += each.Length;

						var merged = new string[total];
						var at     = 0;

						if (expected != null)
						{
							expected.CopyTo(merged, 0);
							at = expected.Length;
						}

						foreach (var each in _tied)
						{
							each.CopyTo(merged, at);
							at += each.Length;
						}

						expected = merged;
					}

					expected = Unguarded_DotGram(expected);

					if (expected == null || expected.Length == 0)
						return _otherwise;

					// A rule that says what its own refusal says (docs/syntax.md §4's `on
					// fail`) writes it as one item, marked with a character no grammar can
					// write. Where one stands here it is the whole answer: the author took
					// the wording, and what else could have stood here is not it.
					for (var i = 0; i < expected.Length; i++)
						if (expected[i].Length > 0 && expected[i][0] == '\u0000')
							return expected[i].Substring(1);

					// A list cut at the cap ends with a mark no grammar can write (Truncated_DotGram);
					// it is not a thing wanted, and the message says there were more.
					var cut = false;

					for (var i = 0; i < expected.Length; i++)
						if (expected[i] == "\u0001")
						{
							cut = true;
							break;
						}

					if (cut)
					{
						var named = new string[expected.Length];
						var count = 0;

						for (var i = 0; i < expected.Length; i++)
							if (expected[i] != "\u0001")
								named[count++] = expected[i];

						expected = new string[count];
						global::System.Array.Copy(named, expected, count);
					}

					// Two sites may ask for the same thing — a literal written in two rules,
					// or the `<` that opens a type argument list in more than one — and a
					// reader is owed one mention of it rather than one per site. Copied
					// rather than compacted where it stands: without a tie this array is the
					// one the generator declared `static readonly`, and rewriting that would
					// change what every later failure says.
					if (expected.Length > 1)
					{
						var unique = Distinct_DotGram(expected, out var kept);

						if (kept < expected.Length)
						{
							expected = new string[kept];
							global::System.Array.Copy(unique, expected, kept);
						}
					}

					if (expected.Length == 0)
						return "Expected many alternatives, among others.";

					return "Expected " + Listed_DotGram(expected, expected.Length) + (cut ? ", among others." : ".");
				}
			}

			/// <summary>
			/// Where the match began, or how far the input could be followed before it
			/// failed. An offset into the whole input, so a <c>long</c>: an input may be a
			/// file larger than an <c>int</c> can index (<see href="{{docs:syntax.md#63-the-input-type-picks-the-execution-mode}}">docs/syntax.md §6.3</see>).
			/// </summary>
			public long Position { get; }

			/// <summary>
			/// How much was matched, in input items, and zero when nothing was. An extent
			/// into a buffer rather than an offset into the input, so an <c>int</c>.
			/// </summary>
			public int Length { get; }

			/// <summary>
			/// The outcome, where it was said as <c>at</c> and the <c>Position</c>, then the value or why there
			/// is none: <c>Success at 0: …</c>, <c>NoMatch at 7: Expected …</c>.
			/// </summary>
			/// <remarks>
			/// The whole of it is written without regard to the culture: the position, an offset into the
			/// whole input as <c>Position</c> is, and over segments an offset into the segments joined; and
			/// a value that formats itself, written as the invariant culture formats it. A value's own
			/// <c>ToString</c> is called as it is, and what it throws is thrown here. A refusal's
			/// <c>Error</c> is built here, as it is wherever it is asked for.
			/// </remarks>
			public override string ToString()
			{
				var said = Outcome.ToString() + " at " + Position.ToString(global::System.Globalization.CultureInfo.InvariantCulture);

				if (IsSuccess)
				{
					object? value = Value;

					return said + ": " + (
						value == null ? "null" :
						value is global::System.IFormattable formattable ? formattable.ToString(null, global::System.Globalization.CultureInfo.InvariantCulture) :
						value.ToString());
				}

				var error = Error;

				return error == null ? said : said + ": " + error;
			}

			internal static Match<T> Success(T value, long position, int length)
			{
				return new Match<T>(Outcome.Success, value, position, length, null, null, null);
			}

			internal static Match<T> Failed(
				Outcome outcome, string otherwise, long position, string[]? expected,
				string[][]? tied)
			{
				return new Match<T>(outcome, default!, position, 0, expected, tied, otherwise);
			}

			/// <summary>
			/// This refusal, said of another reading: at <paramref name="position"/>, of another type,
			/// and with <paramref name="otherwise"/> where it had nothing of its own to say. What it
			/// says is still built where <c>Error</c> is asked for, and not here: a reading made of
			/// others — a whole made of parts, each read where it lies — refuses with the refusal of
			/// the part it stopped at, and a caller that only wants to know pays for none of it.
			/// </summary>
			internal Match<TOther> Refusal<TOther>(long position, string otherwise)
			{
				return Match<TOther>.Failed(Outcome, _otherwise ?? otherwise, position, _expected, _tied);
			}

			/// <summary>
			/// This refusal as an object of its own, or null where the match succeeded: what code
			/// beside the grammar keeps where it cannot keep the match — a match of another reading's
			/// type, or of no one type at all — and forwards without saying anything yet. What it says
			/// is built where it is asked for, as <c>Error</c> is (<c>Refusal_DotGram</c>).
			/// </summary>
			internal Refusal_DotGram? Held_DotGram()
			{
				if (IsSuccess)
					return null;

				return new Refusal_DotGram(_otherwise!, _expected, _tied);
			}
		}

		/// <summary>
		/// A refusal held apart from the match that answered it (<c>Match&lt;T&gt;.Held_DotGram</c>): what
		/// was recorded where the match failed, and nothing built from it. <c>Error</c> and
		/// <c>ToString</c> say what the match's <c>Error</c> says, built on each ask, so that code
		/// holding refusals of several grammars may ask any of them alike.
		/// </summary>
		internal sealed class Refusal_DotGram
		{
			private readonly string _otherwise;

			private readonly string[]? _expected;

			private readonly string[][]? _tied;

			internal Refusal_DotGram(string said, string[]? expected, string[][]? tied)
			{
				_otherwise = said;
				_expected  = expected;
				_tied      = tied;
			}

			/// <summary>Why nothing was recognized: the match's <c>Error</c>, built here and again on each ask.</summary>
			public string Error
			{
				get
				{
					return Match<object?>.Failed(Outcome.NoMatch, _otherwise, 0, _expected, _tied).Error!;
				}
			}

			/// <summary>The same as <c>Error</c>.</summary>
			public override string ToString()
			{
				return Error;
			}
		}

		/// <summary>The items of <paramref name="expected"/> each once, in the order they stand, and how many there are.</summary>
		/// <remarks>
		/// The mark of a cut list is not an item. Short lists are compared item by item; a list of
		/// thousands (a refusal where every keyword of a language was tied) goes through a set kept
		/// per thread, so that the cost grows with the list and not with its square.
		/// </remarks>
		static string[] Distinct_DotGram(string[] expected, out int kept)
		{
			var unique = new string[expected.Length];

			kept = 0;

			if (expected.Length <= 16)
			{
				for (var i = 0; i < expected.Length; i++)
				{
					if (expected[i] == "\u0001")
						continue;

					var seen = false;

					for (var j = 0; j < kept; j++)
					{
						#if DOTGRAM_COUNTS
						DistinctSteps_DotGram++;
						#endif

						if (string.Equals(unique[j], expected[i], global::System.StringComparison.Ordinal))
						{
							seen = true;
							break;
						}
					}

					if (!seen)
						unique[kept++] = expected[i];
				}

				return unique;
			}

			var known = Known_DotGram ??= new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);

			// Emptied at the start as well as at the end: a refusal interrupted between the two (an
			// out-of-memory while the set grew) would leave strings that every later refusal here would leave out.
			known.Clear();

			for (var i = 0; i < expected.Length; i++)
			{
				#if DOTGRAM_COUNTS
				DistinctSteps_DotGram++;
				#endif

				if (expected[i] != "\u0001" && known.Add(expected[i]))
					unique[kept++] = expected[i];
			}

			// Emptied so that the set keeps none of the strings. The room it grew to is kept for the next refusal,
			// bounded by the distinct items of the largest list this thread has refused with; past a few thousand it is let go.
			known.Clear();

			if (kept > 4096)
				Known_DotGram = null;

			return unique;
		}

		/// <summary>
		/// The first <paramref name="count"/> items of <paramref name="items"/> as a person reads them,
		/// <c>'.', Name or Digit</c>; past {{listed}} of them, the first {{listed}} and how many more there were.
		/// </summary>
		/// <remarks>
		/// Every refusal's list is said here, so that its text is bounded whatever the input: where every
		/// keyword of a language could have stood, a list of them all is pages long and says less than its
		/// beginning and its count do. What was wanted stays whole where it is kept as data.
		/// </remarks>
		static string Listed_DotGram(string[] items, int count)
		{
			if (count == 1)
				return items[0];

			if (count <= {{listed}})
				return string.Join(", ", items, 0, count - 1) + " or " + items[count - 1];

			return string.Join(", ", items, 0, {{listed}}) + ", \u2026 and " +
				(count - {{listed}}).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + " more";
		}

		[global::System.ThreadStatic]
		static global::System.Collections.Generic.HashSet<string>? Known_DotGram;

		#if DOTGRAM_COUNTS

		/// <summary>
		/// The items looked at, or compared with one kept, in leaving repeats out of a refusal's list, for a test
		/// that gates the work by counting. <b>Compiled only under <c>DOTGRAM_COUNTS</c>, which no project defines;
		/// it is not a supported setting.</b>
		/// </summary>
		internal static long DistinctSteps_DotGram = 0;

		#endif

		/// <summary>
		/// What was recorded, with the guards that said no where they belong: left out where
		/// anything else was named, and where nothing else was, said as one sentence marked as a
		/// rule's own words are (docs/syntax.md §7.5).
		/// </summary>
		/// <remarks>
		/// A guard is the weakest thing a refusal can name. Where a terminal is named beside it,
		/// that is what would have fit there; where only guards stood, that they said no is the
		/// whole answer, and the message for nothing at all — "Expected more input." at the end of
		/// a line that was all there — was what it used to say.
		/// </remarks>
		static string[]? Unguarded_DotGram(string[]? expected)
		{
			if (expected == null)
				return null;

			var guards = 0;
			var others = 0;

			for (var i = 0; i < expected.Length; i++)
				if (expected[i].Length > 0 && expected[i][0] == '\u0002')
					guards++;
				else if (expected[i] != "\u0001")
					others++;

			if (guards == 0)
				return expected;

			if (others > 0)
			{
				var kept = new string[expected.Length - guards];
				var at   = 0;

				for (var i = 0; i < expected.Length; i++)
					if (expected[i].Length == 0 || expected[i][0] != '\u0002')
						kept[at++] = expected[i];

				return kept;
			}

			// A guard written with its own words (`when @(…) on fail "…"`) says them, as a rule's
			// `on fail` does: the author took the wording, and it is the whole answer.
			for (var i = 0; i < expected.Length; i++)
				if (expected[i].Length > 1 && expected[i][0] == '\u0002' && expected[i][1] == '\u0000')
					return new[] { expected[i].Substring(1) };

			// Named as a list of things wanted is (Listed_DotGram): the first {{listed}}, and how many more there were.
			var said = new global::System.Text.StringBuilder("\u0000");
			var seen = new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);

			for (var i = 0; i < expected.Length; i++)
				if (expected[i].Length > 0 && expected[i][0] == '\u0002' && seen.Add(expected[i]) && seen.Count <= {{listed}})
				{
					if (said.Length > 1)
						said.Append(" or ");

					said.Append(expected[i], 1, expected[i].Length - 1);
				}

			if (seen.Count > {{listed}})
				said.Append(", \u2026 and ").Append((seen.Count - {{listed}}).ToString(global::System.Globalization.CultureInfo.InvariantCulture)).Append(" more");

			return new[] { said.Append(" said no.").ToString() };
		}
		""").Replace("{{listed}}", RefusalText.ListedExpectations.ToString(System.Globalization.CultureInfo.InvariantCulture));

	/// <summary>
	/// What every recognizer carries so that a failure can be described.
	/// </summary>
	/// <remarks>
	/// The name a rule may not take: <see cref="ResultTypes"/> renames its own type
	/// instead if a grammar declares a rule called this.
	/// </remarks>
	internal const string FailureType = "Failure";

	/// <summary>
	/// A suppression whose need is not known where the field is written, written between a
	/// fence for the same reason a state's number is: generated C# cannot contain a control
	/// character, so a mark left unsettled is caught by the generator's own guard rather than
	/// by the consumer's compiler, where it would name nothing (<c>Machine.Graph.Settle</c>).
	/// </summary>
	static string Mark(string field, bool opening)
	{
		return Fence + "P" + field + (opening ? "0" : "1") + Fence;
	}

	const char Fence = '\u0001';

	/// <summary>
	/// Every suppression mark answered: the two lines where nothing assigned the field, and
	/// nothing at all where something did.
	/// </summary>
	/// <remarks>
	/// Read <see cref="Assigned"/> for why this is observed and not derived. Called once the
	/// whole file is written, which is the earliest the answer exists.
	/// </remarks>
	/// <param name="text">The file.</param>
	/// <param name="removed">
	/// Whole lines to leave out, in the order they stand (<c>CSharpEmitter.Unused</c>): left out in the same copy, and
	/// what they assign is not an assignment the file keeps.
	/// </param>
	internal static string Suppressed(string text, IReadOnlyList<(int Begins, int Ends)> removed)
	{
		// One pass over the lines for every statement, and one copy of the text for every mark:
		// the file is megabytes, and a split into lines and a rebuild per mark were seconds of
		// the generator's time on the SQL grammars.
		var fields = new (string Field, string Statement, string Why)[]
		{
			("Looking",    "failure.Looking++",     "no reading of this grammar holds a lookahead"),
			("Seaming",    "failure.Seaming++",     "no reading of this grammar enters the trivia by a method of its own"),
			("Quiet",      "Quiet = true",          "no reading whose failure nothing reads is emitted"),
			("Unasked",    "Unasked = true",        "no reading of this grammar is made for its message alone"),
			("Doors",      "Doors = ",              "no reading of this grammar records after a quiet one"),
			("Began",      "failure.Began = ",      "no reading that begins where it is told is emitted"),
			("Ended",      "failure.Ended = ",      "no whole reading of a rule's text is emitted"),
			("OutOfInput", "failure.OutOfInput = ", "every test in this grammar wants one character"),
			("Trace",      "Trace = ",              "no reading of this file is begun where a sink could be set"),
			("Expected",     "Expected = ",     "every reader of this grammar says its refusals by the rule"),
			("ExpectedMore", "ExpectedMore = ", "every reader of this grammar says its refusals by the rule"),
		};

		var assigned     = new bool[fields.Length];
		var ending       = Lines.Ending;
		var cancellation = Ambient.Current.Cancellation;

		// Asked of the finished text, because that is the compiler's own question: CS0649 fires
		// where no assignment to the field occurs in the compilation, so what decides the
		// suppression is what is IN the file. Recorded at the sites that write one instead, it
		// over-reports: compiling writes into scratch that a discarded branch never lands, and a
		// suppression dropped where nothing assigns is CS0649 in somebody else's build - the one
		// direction this change must never take. That version failed thirteen tests here first.
		// A comment is not an assignment, and the generator writes comments naming these very
		// fields right beside them.
		var skip = 0;

		for (var at = 0; at < text.Length;)
		{
			cancellation.ThrowIfCancellationRequested();

			// A line left out assigns nothing: the spans are whole lines, so a line begins where one does.
			if (skip < removed.Count && at >= removed[skip].Begins)
			{
				if (at < removed[skip].Ends)
				{
					at = removed[skip].Ends;

					continue;
				}

				skip++;

				continue;
			}

			var end  = text.IndexOf(ending, at, StringComparison.Ordinal);
			var from = at;
			var to   = end < 0 ? text.Length : end;

			// The line trimmed as string.Trim would, without making the string.
			while (from < to && char.IsWhiteSpace(text[from]))
				from++;

			while (to > from && char.IsWhiteSpace(text[to - 1]))
				to--;

			if (!(to - from >= 2 && text[from] == '/' && text[from + 1] == '/'))
				for (var i = 0; i < fields.Length; i++)
					if (!assigned[i] && text.IndexOf(fields[i].Statement, from, to - from, StringComparison.Ordinal) >= 0)
						assigned[i] = true;

			at = end < 0 ? text.Length : end + ending.Length;
		}

		// Every mark's line, in the order the marks stand: the mark is alone on its line, so an
		// answer of nothing takes the line with it rather than leaving an indented blank one, and
		// every line of an answer takes the mark's indent. Each mark is the first of its spelling,
		// as when the text was searched again for each.
		var marks = new List<(int At, string? Answer)>();

		for (var i = 0; i < fields.Length; i++)
		{
			cancellation.ThrowIfCancellationRequested();

			var openAt  = text.IndexOf(Mark(fields[i].Field, true), StringComparison.Ordinal);
			var closeAt = text.IndexOf(Mark(fields[i].Field, false), StringComparison.Ordinal);

			if (openAt >= 0)
				marks.Add((openAt, assigned[i] ? null :
					"// Nothing assigns this here: " + fields[i].Why + "." + ending +
					"// A field nothing assigns is CS0649 in somebody else's build, which for one" + ending +
					"// that treats warnings as errors is a broken compilation of a file they did" + ending +
					"// not write." + ending +
					"#pragma warning disable 0649"));

			if (closeAt >= 0)
				marks.Add((closeAt, assigned[i] ? null : "#pragma warning restore 0649"));
		}

		if (marks.Count == 0 && removed.Count == 0)
			return text;

		marks.Sort(static (a, b) => a.At.CompareTo(b.At));

		var built  = new StringBuilder(text.Length);
		var copied = 0;
		var next   = 0;

		foreach (var (at, answer) in marks)
		{
			var opened = text.LastIndexOf(ending, at, StringComparison.Ordinal);
			var begins = opened < 0 ? 0 : opened + ending.Length;
			var closed = text.IndexOf(ending, at, StringComparison.Ordinal);
			var ends   = closed < 0 ? text.Length : closed + ending.Length;

			// The lines left out before this one; a mark inside them goes with them.
			for (; next < removed.Count && removed[next].Begins <= begins; next++)
				if (removed[next].Begins >= copied)
				{
					built.Append(text, copied, removed[next].Begins - copied);
					copied = removed[next].Ends;
				}

			// A second mark on a line already taken went with it.
			if (begins < copied)
				continue;

			built.Append(text, copied, begins - copied);

			if (answer is not null)
			{
				var indent = text.Substring(begins, at - begins);

				built.Append(indent).Append(answer.Replace(ending, ending + indent)).Append(ending);
			}

			copied = ends;
		}

		for (; next < removed.Count; next++)
			if (removed[next].Begins >= copied)
			{
				built.Append(text, copied, removed[next].Begins - copied);
				copied = removed[next].Ends;
			}

		built.Append(text, copied, text.Length - copied);

		return built.ToString();
	}

	internal sealed class Assigned
	{
		/// <summary>Whether an assignment to each was written anywhere in this file.</summary>
		internal bool Quiet { get; private set; }

		/// <inheritdoc cref="Quiet"/>
		internal bool Looking { get; private set; }

		/// <inheritdoc cref="Quiet"/>
		internal bool Began { get; private set; }

		/// <inheritdoc cref="Quiet"/>
		internal bool OutOfInput { get; private set; }

		/// <summary>Said by the site that writes one, whichever machine it belongs to.</summary>
		/// <remarks>
		/// One accumulator and not a question asked of a list of machines: the machine that reads
		/// a terminal again is not among the file's, and a grammar read as kinds has a lexical half
		/// whose machines are not either. Asking "did any of these write it" was the first version
		/// of this and it answered <b>no</b> for a file with three hundred and eighty-six of them.
		/// </remarks>
		internal void Quieted()
		{
			Quiet = true;
		}

		/// <inheritdoc cref="Quieted"/>
		internal void Looked()
		{
			Looking = true;
		}

		/// <inheritdoc cref="Quieted"/>
		internal void Beginning()
		{
			Began = true;
		}

		/// <inheritdoc cref="Quieted"/>
		internal void RanOut()
		{
			OutOfInput = true;
		}
	}

	/// <summary>
	/// The fields of the failure struct that a file carries only where something in it writes or
	/// reads them (<see cref="FailureStructWith"/>).
	/// </summary>
	[Flags]
	internal enum FailureFields
	{
		None            = 0,
		Reach           = 1 << 0,
		Stood           = 1 << 1,
		Starved         = 1 << 2,
		Expected        = 1 << 3,
		ExpectedMore    = 1 << 4,
		RecoveryOrdinal = 1 << 5,
		Looking         = 1 << 6,
		Quiet           = 1 << 7,
		Began           = 1 << 8,
		Trace           = 1 << 9,
		Unasked         = 1 << 10,
		Doors           = 1 << 11,
		Ended           = 1 << 12,
		Origin          = 1 << 13,
		OriginLines     = 1 << 14,
		Seaming         = 1 << 15,
		Limits          = 1 << 16,
		Looked          = 1 << 17,
	}

	/// <summary>
	/// The record of the best failure a match saw, threaded through every recognizer.
	/// </summary>
	/// <remarks>
	/// A struct passed by <c>ref</c> rather than more <c>out</c> parameters, and that is
	/// the point of it: what a failure has to say can grow, and each addition would
	/// otherwise be another parameter on every recognizer and another edit at every call
	/// site.
	/// </remarks>
	/// <param name="fields">Which of the fields that only some files need this one carries.</param>
	internal static string FailureStructWith(FailureFields fields)
	{
		return Lines.Normalize(FailureStruct)
			.Replace(
				"	{{began}}" + Lines.Ending,
				(fields & FailureFields.Began) != 0 ? Lines.Normalize(BeganField) + Lines.Ending : "")
			.Replace(
				"	{{ended}}" + Lines.Ending,
				(fields & FailureFields.Ended) != 0 ? Lines.Normalize(EndedField) + Lines.Ending : "")
			.Replace(
				"	{{origin}}" + Lines.Ending,
				(fields & FailureFields.Origin) != 0 ? Lines.Normalize(OriginField) + Lines.Ending : "")
			.Replace(
				"	{{originLines}}" + Lines.Ending,
				(fields & FailureFields.OriginLines) != 0 ? Lines.Normalize(OriginLinesField) + Lines.Ending : "")
			.Replace("\t{{recoveryOrdinal}}" + Lines.Ending, (fields & FailureFields.RecoveryOrdinal) != 0 ? "\tpublic int RecoveryOrdinal { get; set; }" + Lines.Ending : "")
			.Replace(
				"\t{{reach}}" + Lines.Ending,
				(fields & FailureFields.Reach) != 0 ? Lines.Normalize(ReachField) + Lines.Ending : "")
			.Replace(
				"\t{{stood}}" + Lines.Ending,
				(fields & FailureFields.Stood) != 0 ? Lines.Normalize(StoodField) + Lines.Ending : "")
			.Replace(
				"\t{{starved}}" + Lines.Ending,
				(fields & FailureFields.Starved) != 0 ? Lines.Normalize(StarvedField) + Lines.Ending : "")
			.Replace(
				"\t{{expected}}" + Lines.Ending,
				(fields & FailureFields.Expected) != 0 ? Lines.Normalize(ExpectedField) + Lines.Ending : "")
			.Replace(
				"\t{{expectedMore}}" + Lines.Ending,
				(fields & FailureFields.ExpectedMore) != 0 ? Lines.Normalize(ExpectedMoreField) + Lines.Ending : "")
			.Replace(
				"\t{{looking}}" + Lines.Ending,
				(fields & FailureFields.Looking) != 0 ? Lines.Normalize(LookingField) + Lines.Ending : "")
			.Replace(
				"\t{{looked}}" + Lines.Ending,
				(fields & FailureFields.Looked) != 0 ? Lines.Normalize(LookedField) + Lines.Ending : "")
			.Replace(
				"\t{{seaming}}" + Lines.Ending,
				(fields & FailureFields.Seaming) != 0 ? Lines.Normalize(SeamingField) + Lines.Ending : "")
			.Replace(
				"\t{{quiet}}" + Lines.Ending,
				(fields & FailureFields.Quiet) != 0 ? Lines.Normalize(QuietField) + Lines.Ending : "")
			.Replace(
				"\t{{unasked}}" + Lines.Ending,
				(fields & FailureFields.Unasked) != 0 ? Lines.Normalize(UnaskedField) + Lines.Ending : "")
			.Replace(
				"\t{{doors}}" + Lines.Ending,
				(fields & FailureFields.Doors) != 0 ? Lines.Normalize(DoorsField) + Lines.Ending : "")
			.Replace(
				"\t{{limits}}" + Lines.Ending,
				(fields & FailureFields.Limits) != 0 ? Lines.Normalize(LimitsField) + Lines.Ending : "")
			.Replace(
				"\t{{trace}}" + Lines.Ending,
				(fields & FailureFields.Trace) != 0 ? Lines.Normalize(TraceField) + Lines.Ending : "")
			// Whether each of these fields needs its suppression is not known here: the field is
			// emitted where the capability is present, and the suppression is needed where nothing
			// assigns it, which only the sites that write the assignments know. So a mark goes in,
			// and Suppressed puts the answer there once everything has been written.
			.Replace("{{suppress:Looking}}", Mark("Looking", true))
			.Replace("{{restore:Looking}}", Mark("Looking", false))
			.Replace("{{suppress:Seaming}}", Mark("Seaming", true))
			.Replace("{{restore:Seaming}}", Mark("Seaming", false))
			.Replace("{{suppress:Quiet}}", Mark("Quiet", true))
			.Replace("{{restore:Quiet}}", Mark("Quiet", false))
			.Replace("{{suppress:Unasked}}", Mark("Unasked", true))
			.Replace("{{restore:Unasked}}", Mark("Unasked", false))
			.Replace("{{suppress:Doors}}", Mark("Doors", true))
			.Replace("{{restore:Doors}}", Mark("Doors", false))
			.Replace("{{suppress:Began}}", Mark("Began", true))
			.Replace("{{restore:Began}}", Mark("Began", false))
			.Replace("{{suppress:Ended}}", Mark("Ended", true))
			.Replace("{{restore:Ended}}", Mark("Ended", false))
			.Replace("{{suppress:OutOfInput}}", Mark("OutOfInput", true))
			.Replace("{{restore:OutOfInput}}", Mark("OutOfInput", false))
			.Replace("{{suppress:Trace}}", Mark("Trace", true))
			.Replace("{{restore:Trace}}", Mark("Trace", false))
			.Replace("{{suppress:Expected}}", Mark("Expected", true))
			.Replace("{{restore:Expected}}", Mark("Expected", false))
			.Replace("{{suppress:ExpectedMore}}", Mark("ExpectedMore", true))
			.Replace("{{restore:ExpectedMore}}", Mark("ExpectedMore", false));
	}

	/// <summary>Where a reading that begins where it is told read its value, past the trivia at it.</summary>
	/// <remarks>
	/// Not about a failure, and here because this is what every recognizer already carries: a
	/// field rather than another <c>out</c> on every one of them, which is the whole reason the
	/// record of a failure is a struct passed by <c>ref</c>. The entry of a reading that begins
	/// where it is told writes it once, after the trivia and before the rule, and <c>Position</c>
	/// is read off it (§6.3): a value begins where it begins, not where the caller was looking.
	/// </remarks>
	const string BeganField = """
		/// <summary>Where the value begins: past the trivia the reading started on.</summary>
		{{suppress:Began}}
		public int Began;
		{{restore:Began}}
		""";

	/// <summary>Where a whole reading's value ended, before the trivia after it.</summary>
	/// <remarks>
	/// The other half of <see cref="BeganField"/> for a whole reading of a rule whose value is its
	/// extent: the entry writes both between the trivia and the rule, and the value is cut from
	/// between the two, leaving out the trivia on either side (§6).
	/// </remarks>
	const string EndedField = """
		/// <summary>Where the value of a whole reading ends: before the trivia after it.</summary>
		{{suppress:Ended}}
		public int Ended;
		{{restore:Ended}}
		""";

	/// <summary>Where the text a reading is handed begins in the whole input.</summary>
	/// <remarks>
	/// Not about a failure either, and here for the reason <c>Began</c> is: a reading through a
	/// window hands the machine what the window holds, and a value it locates is told a place in
	/// the input, which is that much further on. Written by the reading where it hands over the
	/// window, zero everywhere else (CSharpEmitter.Places).
	/// </remarks>
	const string OriginField = """
		/// <summary>Where the text being read begins in the input: zero, except through a window.</summary>
		public long Origin;
		""";

	/// <summary>
	/// The lines before the text a reading is handed, for a recovery the engine reads out of a window
	/// that tells a line or a column (CSharpEmitter.PlacesLines). Zero everywhere else, which a count
	/// over the text then answers alone.
	/// </summary>
	const string OriginLinesField = """
		/// <summary>The lines before the text being read.</summary>
		public int OriginLine;

		/// <summary>The characters of its first line before it.</summary>
		public int OriginColumn;

		/// <summary>One where it begins with a <c>\n</c> closing a <c>\r</c> before it, which is no line of its own.</summary>
		public int OriginSkip;
		""";

	const string FailureStruct = """
		/// <summary>Where a match got before it gave up, and why.</summary>
		struct Failure
		{
			/// <summary>
			/// The furthest position the input was followed to. Zero on a match that
			/// succeeded without ever backtracking, and meaningless unless one failed.
			/// </summary>
			public int Position;
			{{recoveryOrdinal}}

			/// <summary>
			/// Where something wanted more input than remained, one past the position, or
			/// zero — what <c>Outcome</c> tells "the input ran out" from "the input did
			/// not fit" by (§7.5).
			/// </summary>
			/// <remarks>
			/// <para>
			/// A position rather than a flag, and written straight here rather than
			/// threaded through <c>Fail:</c> like <c>Expected</c>: what the boundary asks
			/// is whether the <em>furthest</em> failure ran out, so a room check that
			/// failed somewhere the parse later got past answers by not matching
			/// <c>Position</c>. Nothing has to be adopted, nothing has to be cleared, and
			/// the automaton's own unwinding is untouched — which is why this costs a
			/// store on a failure path and nothing anywhere else.
			/// </para>
			/// <para>
			/// The furthest such place, and not the last: backtracking asks the same test again
			/// further back, where it may lack room too, and a later write of a smaller place
			/// hid that the furthest failure had run out (<c>@aab</c> against <c>'a'* &amp; "abc"</c>).
			/// </para>
			/// <para>
			/// One past, because a zeroed struct has to mean "nowhere" and zero is a
			/// position. Only a test wanting more than one character writes it: one
			/// wanting a single character can only fail for want of room at the very end
			/// of the input, which the boundary reads off <c>Position</c> itself.
			/// </para>
			/// </remarks>
			{{suppress:OutOfInput}}
			public int OutOfInput;
			{{restore:OutOfInput}}
			{{began}}
			{{ended}}
			{{origin}}
			{{originLines}}
			{{reach}}
			{{stood}}
			{{starved}}
			{{expected}}
			{{expectedMore}}
			{{looking}}
			{{looked}}
			{{seaming}}
			{{quiet}}
			{{unasked}}
			{{doors}}
			{{limits}}
			{{trace}}
		}
		""";

	/// <summary>
	/// The field a recovering grammar needs beside <c>Position</c>, and one that a grammar
	/// not using recovery does not carry.
	/// </summary>
	/// <remarks>
	/// <c>Position</c> is the whole parse's furthest and something further along may
	/// already have raised it, so it cannot say whether <b>this</b> element began. This one
	/// is reset where each element begins, which is exactly the question §8.2 asks.
	/// </remarks>
	const string ReachField = """

			/// <summary>How far the element a recovering repetition last began got.</summary>
			public int Reach;
		""";

	/// <summary>
	/// The fields a grammar whose rejected elements are told what would have fit carries beside
	/// <c>Position</c> (Expecting_DotGram).
	/// </summary>
	const string StoodField = """

			/// <summary>
			/// Where the furthest refusal stood when the turn of a recovering repetition last began,
			/// and how many sets tied there then: what is recorded at that place since is the turn's.
			/// </summary>
			public int Stood;

			/// <summary>See <c>Stood</c>.</summary>
			public int Tied;
		""";

	/// <summary>
	/// What would have fit where the match gave up, or null when nothing at the furthest
	/// position was a plain literal or element test.
	/// </summary>
	/// <remarks>
	/// Set beside <c>Position</c>, at the same moment and by the same reasoning: replaced
	/// on a new furthest position, added to on a tie with the current one, left alone
	/// otherwise. Threaded the same way — a second field on a struct already passed by
	/// <c>ref</c>, not a new parameter.
	/// <para>
	/// The ordinary case — a furthest position that keeps advancing, which is most of
	/// them, including every attempt that goes on to succeed — costs a reference
	/// assignment and nothing more: a plain array straight from wherever the generator
	/// already declared it, not a copy. <see cref="ExpectedMoreField"/> is the one that
	/// costs something, and only a grammar that can actually reach a tie carries it.
	/// </para>
	/// <para>
	/// Where every reader of the file says its refusals by the rule, nothing names it and it is left out
	/// (<c>CSharpEmitter.Unused</c>); where only a trace's end reads it, nothing assigns it (<c>Suppressed</c>).
	/// </para>
	/// </remarks>
	const string ExpectedField = """
			// <used .Expected>

				/// <summary>
			/// What would have fit at the furthest position, or null. Meaningless unless
			/// the match failed. A reference into one of the generator's own arrays, not
			/// a copy of it.
			/// </summary>
			{{suppress:Expected}}
			public string[]? Expected;
			{{restore:Expected}}
			// </used>
		""";

	/// <summary>
	/// The field a grammar needs beside <see cref="ExpectedField"/> only if it can ever
	/// reach a genuine tie for the furthest position — a flat-lowered grammar's single,
	/// unconditional attempt never can (<c>Machine.Flat.cs</c>'s own <c>Fail:</c>), so it
	/// declares <see cref="ExpectedField"/> alone and would otherwise carry a field
	/// nothing ever assigns.
	/// </summary>
	/// <remarks>Left out, or kept unassigned, as <see cref="ExpectedField"/> is.</remarks>
	const string ExpectedMoreField = """
			// <used .ExpectedMore>

			/// <summary>
			/// A second array and beyond, where more than one terminal tied for the
			/// furthest position. Null until an actual tie needs one, and emptied rather
			/// than dropped when the furthest position moves on: a parse that ties once
			/// tends to tie again, and a list per tie was an allocation per operand.
			/// </summary>
			{{suppress:ExpectedMore}}
			public global::System.Collections.Generic.List<string[]>? ExpectedMore;
			{{restore:ExpectedMore}}
			// </used>
		""";

	/// <summary>The counter of the characters every machine's scans went over (Machine.Recognized), for a build that counts.</summary>
	internal const string RecognizedCounter = """
		#if DOTGRAM_COUNTS

		/// <summary>
		/// The characters the scans of every machine of the class stepped over, summed over every reading: from
		/// where an engine called one to where it matched or refused, what a scan gave back, and what an engine's
		/// search for the end of its turns went over. For a test that gates them by counting rather than by a clock.
		/// <b>Compiled only under <c>DOTGRAM_COUNTS</c>, which no project defines; it is not a supported setting.</b>
		/// </summary>
		internal static long Recognized_DotGram = 0;

		#endif
		""";

	/// <summary>
	/// Where a reading's ties go, and what a refusal hands over of them: the list is the thread's,
	/// taken by a reading's first tie and given back with the refusal, so that a refusal read twice
	/// for its message allocates no list of its own — one tie was a list and its array, a hundred
	/// bytes a refusal, on every ladder's refusal.
	/// </summary>
	internal const string TiesSupport = """
		// <used Ties_DotGram>
		/// <summary>
		/// A list for the sets that tie, kept on the thread between readings: taken by the first tie
		/// of a reading (Ties_DotGram), given back where the refusal is handed over (Handed_DotGram),
		/// null while a reading holds it. A reading on another thread, or one begun inside a
		/// construction while this one is held, takes a list of its own.
		/// </summary>
		[global::System.ThreadStatic]
		private static global::System.Collections.Generic.List<string[]>? _spareTies;
		// </used>

		// <used Ties_DotGram>
		/// <summary>The thread's list for a reading's ties, or a new one where a reading holds it.</summary>
		private static global::System.Collections.Generic.List<string[]> Ties_DotGram()
		{
			var ties = _spareTies;

			if (ties == null)
				return new TieList_DotGram();

			_spareTies = null;

			return ties;
		}
		// </used>

		// <used TieCap_DotGram>
		/// <summary>
		/// How many sets are kept for the furthest position when they tie. A grammar that reaches one place by
		/// as many ways as it has of splitting its input says the same sets once for each, two to the n of them,
		/// and a list that kept them all was gigabytes on forty characters. Past this many the message names the
		/// first ones and says so (<c>Truncated_DotGram</c>).
		/// </summary>
		/// <remarks>
		/// Measured: over the generator's own tests and the shipped grammars' refusal corpora no refusal tied
		/// more than 4095 sets at one place (a delimiter-recovery test); four times that is 16380, rounded up
		/// to the ceiling of 16384, so that the message of no ordinary refusal is cut. A list of this length is
		/// 128 KB.
		/// </remarks>
		private const int TieCap_DotGram = 16384;
		// </used>

		// <used Truncated_DotGram>
		/// <summary>
		/// The mark the list ends with once it is cut: one item no grammar can write, which every message skips
		/// and answers for with ", among others". A set of its own, shared by every list.
		/// </summary>
		private static readonly string[] Truncated_DotGram = new string[] { "\u0001" };
		// </used>
		// <counted>

		#if DOTGRAM_COUNTS

		/// <summary>
		/// The sets the searches of the list of ties looked at, summed over every reading, for a test that
		/// gates them by counting rather than by a clock. <b>Compiled only under <c>DOTGRAM_COUNTS</c>, which
		/// no project defines; it is not a supported setting.</b>
		/// </summary>
		internal static long TiesVisited_DotGram = 0;

		#endif
		// </counted>

		// <used TiesCounted_DotGram>
		/// <summary>
		/// How long the list of ties grows before it keeps count of what it holds (<c>TieList_DotGram</c>):
		/// below it a search of the list costs less than the count.
		/// </summary>
		private const int TiesCounted_DotGram = 32;
		// </used>

		// <used TieList_DotGram>
		/// <summary>
		/// The list of the sets that tied, which once it is long keeps count of what it holds, so that
		/// whether it holds a set, or a rule's own words, is answered without a search of it.
		/// </summary>
		/// <remarks>
		/// A refusal reached by many ways asks the list at every way: a choice refused over a call
		/// (<c>Refuse_DotGram_Over</c>) whether it holds a rule's own words and the set the call said, a
		/// guard whether it is held already. A search each time was the length of the list per way:
		/// seconds where a few thousand sets tied. The count is kept by what adds sets here and takes
		/// them out (<c>Added_DotGram</c>, <c>Removed_DotGram</c>, <c>Untied_DotGram</c>); a list
		/// emptied by a <c>Clear</c> anywhere else is found empty by the next of them, and counted again
		/// from nothing once it is long again.
		/// </remarks>
		private sealed class TieList_DotGram : global::System.Collections.Generic.List<string[]>
		{
			/// <summary>Whether what the list holds is counted (<see cref="Held"/>).</summary>
			internal bool Counted;

			/// <summary>How many times each set the list holds is in it, while it is counted.</summary>
			internal global::System.Collections.Generic.Dictionary<string[], int>? Held;
			// <direct>

			/// <summary>How many of the sets in the list hold a rule's own words, while it is counted.</summary>
			internal int Worded;
			// </direct>
		}
		// </used>

		// <used Counting_DotGram>
		/// <summary>
		/// Whether the list keeps count of what it holds: from the first question asked of it once it is
		/// long, until it is found empty.
		/// </summary>
		/// <remarks>
		/// A short list is searched, counted or not: the length is asked first, so that a refusal that
		/// ties a few sets pays one comparison. A count left by a <c>Clear</c> it was not told of is
		/// dropped by the next set added (<c>Added_DotGram</c>), before anything reads it.
		/// </remarks>
		[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
		private static bool Counting_DotGram(global::System.Collections.Generic.List<string[]> more)
		{
			if (more.Count < TiesCounted_DotGram || !(more is TieList_DotGram list))
				return false;

			if (list.Counted)
				return true;

			return Count_DotGram(list);
		}
		// </used>

		// <used Count_DotGram>
		/// <summary>Counts what a long list holds, the first time it is asked something.</summary>
		private static bool Count_DotGram(TieList_DotGram list)
		{
			var held = list.Held ??= new global::System.Collections.Generic.Dictionary<string[], int>();
			// <counted>

			#if DOTGRAM_COUNTS
			TiesVisited_DotGram += list.Count;
			#endif
			// </counted>

			held.Clear();
			// <direct>
			list.Worded = 0;
			// </direct>
			list.Counted = true;

			foreach (var one in list)
				Tally_DotGram(list, one, 1);

			return true;
		}
		// </used>

		// <used Tally_DotGram>
		/// <summary>One more of a set, or one fewer, in a list that is counted.</summary>
		private static void Tally_DotGram(TieList_DotGram list, string[] set, int by)
		{
			var held = list.Held!;

			held.TryGetValue(set, out var times);

			times += by;

			if (times == 0)
				held.Remove(set);
			else
				held[set] = times;
			// <direct>

			if (Spoke_DotGram(set))
				list.Worded += by;
			// </direct>
		}
		// </used>

		// <used HoldsTie_DotGram>
		/// <summary>Whether the list holds the set.</summary>
		[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
		private static bool HoldsTie_DotGram(global::System.Collections.Generic.List<string[]> more, string[] set)
		{
			if (Counting_DotGram(more))
				return ((TieList_DotGram)more).Held!.ContainsKey(set);
			// <counted>

			#if DOTGRAM_COUNTS
			TiesVisited_DotGram += more.Count;
			#endif
			// </counted>

			return more.Contains(set);
		}
		// </used>

		// <used Added_DotGram>
		/// <summary>Appends a set to the list, and counts it where the list is counted.</summary>
		[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
		private static void Added_DotGram(global::System.Collections.Generic.List<string[]> more, string[] set)
		{
			if (more is TieList_DotGram { Counted: true } list)
			{
				if (list.Count == 0)
					list.Counted = false;
				else
					Tally_DotGram(list, set, 1);
			}

			more.Add(set);
		}
		// </used>

		// <used Removed_DotGram>
		/// <summary>Takes the set at a place out of the list, and out of its count where it is counted.</summary>
		private static void Removed_DotGram(global::System.Collections.Generic.List<string[]> more, int at)
		{
			if (more is TieList_DotGram { Counted: true } list)
				Tally_DotGram(list, list[at], -1);

			more.RemoveAt(at);
		}
		// </used>
		// <untied>

		// <used Untied_DotGram>
		/// <summary>Takes back the sets after the first so many, and out of the count where the list is counted.</summary>
		private static void Untied_DotGram(global::System.Collections.Generic.List<string[]> more, int from)
		{
			if (more is TieList_DotGram { Counted: true } list)
				for (var at = from; at < list.Count; at++)
					Tally_DotGram(list, list[at], -1);

			more.RemoveRange(from, more.Count - from);
		}
		// </used>
		// </untied>
		// <direct>

		// <used Untie_DotGram>
		/// <summary>
		/// Takes the first of a set out of the list, where it holds one: by the count where the list is
		/// counted, so that a set it does not hold is not searched for, and otherwise by one search.
		/// </summary>
		private static void Untie_DotGram(global::System.Collections.Generic.List<string[]> more, string[] set)
		{
			if (Counting_DotGram(more) && !((TieList_DotGram)more).Held!.ContainsKey(set))
				return;

			var at = more.IndexOf(set);

			if (at >= 0)
				Removed_DotGram(more, at);
		}
		// </used>

		// <used Spoke_DotGram>
		/// <summary>Whether a set holds a rule's own words for its refusal (§4's <c>on fail</c>).</summary>
		static bool Spoke_DotGram(string[]? expected)
		{
			if (expected != null)
				foreach (var one in expected)
					if (one.Length > 0 && one[0] == '\u0000')
						return true;

			return false;
		}
		// </used>
		// </direct>

		// <used Tie_DotGram>
		/// <summary>
		/// Records a set that tied for the furthest position: kept while the list holds fewer than the cap, then
		/// once the mark of the cut, then not at all. By the length of the list and not by a flag, so that a
		/// tail given back (a call's sets, a replayed reading's) reopens the list as it was.
		/// </summary>
		/// <remarks>
		/// A guard that said no is the weakest thing a refusal can say (<c>Unguarded_DotGram</c>), and it
		/// never costs a set that names something its place: it is kept once however often it is asked
		/// here, only while there is room, and gives its place up to a set that names something once
		/// the list is full.
		/// </remarks>
		private static void Tie_DotGram(ref Failure failure, string[] expected)
		{
			var more = failure.ExpectedMore;

			if (more == null)
				failure.ExpectedMore = more = Ties_DotGram();

			if (Guarding_DotGram(expected))
			{
				if (more.Count < TieCap_DotGram && !ReferenceEquals(failure.Expected, expected) && !HoldsTie_DotGram(more, expected))
					Added_DotGram(more, expected);

				return;
			}

			if (more.Count < TieCap_DotGram)
			{
				Added_DotGram(more, expected);

				return;
			}

			// Past the cap the list holds no guard, and a tie there is dropped without a search: a guard
			// enters only below the cap, and the mark of the cut is appended only at the cap, once a search
			// found none. Only this method appends to the list (through Added_DotGram); everything else
			// takes sets out of it, and whatever comes to append elsewhere has to keep this so. A search on
			// every tie past the cap was the whole list per way, seconds for a refusal reached a few hundred
			// thousand ways.
			if (more.Count > TieCap_DotGram)
				return;
			// <counted>

			#if DOTGRAM_COUNTS
			TiesVisited_DotGram += more.Count;
			#endif
			// </counted>

			for (var at = more.Count - 1; at >= 0; at--)
				if (Guarding_DotGram(more[at]))
				{
					Removed_DotGram(more, at);
					Added_DotGram(more, expected);

					return;
				}

			if (more.Count == TieCap_DotGram)
				Added_DotGram(more, Truncated_DotGram);
		}
		// </used>

		// <used Guarding_DotGram>
		/// <summary>Whether a set is a guard that said no, which is all such a set holds (Machine.Guarded).</summary>
		private static bool Guarding_DotGram(string[] set)
		{
			return set.Length == 1 && set[0].Length > 0 && set[0][0] == '\u0002';
		}
		// </used>
		// <tied>

		// <used Tied_DotGram>
		/// <summary>The sets that tied, as the match keeps them: an array, or null where none did. The list stays as it is, for the sink to read.</summary>
		private static string[][]? Tied_DotGram(global::System.Collections.Generic.List<string[]>? ties)
		{
			return ties == null || ties.Count == 0 ? null : ties.ToArray();
		}
		// </used>
		// </tied>
		// <handed>

		// <used Handed_DotGram>
		/// <summary>
		/// The sets that tied, as the match keeps them: an array, or null where none did — from a
		/// reading that is over, whose list is emptied and kept for the next reading on this thread.
		/// </summary>
		private static string[][]? Handed_DotGram(global::System.Collections.Generic.List<string[]>? ties)
		{
			if (ties == null)
				return null;

			var tied = ties.Count == 0 ? null : ties.ToArray();

			ties.Clear();
			_spareTies = ties;

			return tied;
		}
		// </used>
		// </handed>
		""";

	/// <summary>The reusable state owned by the automaton.</summary>
	/// <remarks>
	/// <c>Reset</c> runs after every reading, and a lexical grammar reads every token that builds a
	/// value twice (once measured, once for the value). Only a materialization writes the value and
	/// link tables, so a reading that built nothing returns before clearing them: the clear was a
	/// call per value table, a cost that grew with the grammar's types rather than with the token.
	/// </remarks>
	const string ParserRuntimeTemplate = """
		private sealed class Parser_DotGram
		{
			internal readonly ParserArena_DotGram Entries = new ParserArena_DotGram();
			object?[] _values = global::System.Array.Empty<object?>();
			/*TYPED_FIELDS*/
			/*CACHE_FIELD*/
			/*LOCATED_FIELD*/
			/*ORIGIN_FIELD*/
			/*ORIGIN_LINES_FIELD*/
			/*EXPECTED_FIELD*/
			int[] _linkHeads = global::System.Array.Empty<int>();
			int[] _linkNexts = global::System.Array.Empty<int>();

			/// <summary>
			/// The calls whose values the accepted derivation reaches, in the order they were
			/// reached from the root.
			/// </summary>
			/// <remarks>
			/// Written afresh on every materialization and read back to front, so unlike the
			/// link tables it needs no initial value — what is past the count written this
			/// time is never looked at.
			/// </remarks>
			int[] _owners = global::System.Array.Empty<int>();
			/*MARK_FIELD*/
			internal int LinkedUpTo;
			int _valuesUsed;

			/// <summary>The entry the parse holding this arena was rented by: the rule asked for and whether whole (Machine.EntryNumber).</summary>
			internal int Renter;

			/// <summary>The entry whose parse last used the room, or that made the arena: its parses age it by whole rounds.</summary>
			internal int Owner;

			internal object?[] Materialization(int count)
			{
				// Doubled, not sized to fit exactly: a `when` guard calls this once per
				// evaluation, and a repeated record with a guard inside the repeat would
				// otherwise pay for a fresh copy of the whole table on every turn, turning
				// an O(n) parse back into the O(n^2) the incremental materializer exists to
				// avoid.
				if (_values.Length < count)
					global::System.Array.Resize(ref _values, global::System.Math.Max(count, _values.Length * 2));
				/*TYPED_RESIZE*/
				/*CACHE_RESIZE*/

				// Grown here, alongside the value table, rather than where the links are
				// read — a guard that finds everything it needs already built calls this
				// and nothing else, and a link table sized only where it is read would fall
				// out of step with `_valuesUsed`, which is exactly what Reset and Truncate
				// walk off the end of.
				Grow(ref _linkHeads, count);
				Grow(ref _linkNexts, count);

				// No `Grow`: nothing here is carried between calls, so a plain resize is
				// what it needs and the -1 fill would be work for nobody.
				if (_owners.Length < count)
					global::System.Array.Resize(ref _owners, global::System.Math.Max(count, _owners.Length * 2));

				/*MARK_RESIZE*/
				_valuesUsed = count;

				return _values;
			}

			/*TYPED_ACCESS*/
			/*CACHE_ACCESS*/
			internal int[] MaterializationHeads() => _linkHeads;
			internal int[] MaterializationNexts() => _linkNexts;
			internal int[] MaterializationOwners() => _owners;
			/*MARK_ACCESS*/

			// Grown, not rebuilt: a link written for an index below `count` on an earlier,
			// smaller call is still the answer for that index, and re-zeroing it would erase
			// it. Only the newly reachable slots need a fresh -1.
			static void Grow(ref int[] links, int count)
			{
				if (links.Length < count)
				{
					var from = links.Length;

					global::System.Array.Resize(ref links, global::System.Math.Max(count, from * 2));

					for (var i = from; i < links.Length; i++)
						links[i] = -1;
				}
			}

			/*CACHE_TRUNCATE*/
			/*HELD_RUNTIME*/
			internal void Reset()
			{
				Entries.Clear();
				/*LOCATED_RESET*/
				/*HELD_RESET*/
				/*ORIGIN_RESET*/
				/*ORIGIN_LINES_RESET*/
				/*EXPECTED_RESET*/
				LinkedUpTo = 0;

				// A reading that built no value (a measure) wrote no table.
				if (_valuesUsed == 0)
					return;

				var used = _valuesUsed;

				global::System.MemoryExtensions.AsSpan(_values, 0, used).Clear();
				/*TYPED_RESET*/
				/*CACHE_RESET*/

				// A rule call that captures nothing this parse never writes its own head, so
				// whatever a previous parse through the same pooled slot left there has to be
				// cleared here instead — otherwise a lookup falls through to a stale chain from
				// an earlier parse, one that can splice into a cycle once enough reuse has
				// pointed two heads at each other.
				global::System.MemoryExtensions.AsSpan(_linkHeads, 0, used).Fill(-1);
				global::System.MemoryExtensions.AsSpan(_linkNexts, 0, used).Fill(-1);

				_valuesUsed = 0;
			}
		}

		private sealed class ParserArena_DotGram
		{
			ParserEntry[] _items = global::System.Array.Empty<ParserEntry>();

			internal int Count { get; private set; }

			/// <summary>
			/// The most entries the arena held during the reading before the last clear: the use that
			/// reading made of its room.
			/// </summary>
			/// <remarks>
			/// A parser is reset before it goes back to the pool, so by the time the pool asks whether
			/// the room was wanted <see cref="Count"/> is nought for every reading; and a refused reading
			/// unwinds every entry before that, so even the count at the clear says nothing of how far
			/// the reading grew. The peak is kept where entries are taken off, which is off the path
			/// that adds them.
			/// </remarks>
			internal int Used;

			int _peak;

			internal int Capacity { get { return _items.Length; } }

			internal ParserEntry this[int index]
			{
				get => _items[index];
				set => _items[index] = value;
			}

			internal void Add(ParserEntry entry)
			{
				if (Count == _items.Length)
					global::System.Array.Resize(ref _items, Count == 0 ? 16 : Count * 2);

				_items[Count++] = entry;
			}

			internal void RemoveAt(int index)
			{
				var after = Count - index - 1;

				if (after > 0)
					global::System.Array.Copy(_items, index + 1, _items, index, after);

				if (Count > _peak)
					_peak = Count;

				Count--;
			}

			internal void RemoveRange(int index, int count)
			{
				if (count == 0)
					return;

				var after = Count - index - count;

				if (after > 0)
					global::System.Array.Copy(_items, index + count, _items, index, after);

				if (Count > _peak)
					_peak = Count;

				Count -= count;
			}

			internal void Clear()
			{
				Used  = Count > _peak ? Count : _peak;
				Count = 0;
				_peak = 0;
			}
		}

		private readonly struct ParserEntry
		{
			internal const int Choice = 1;
			internal const int Call   = 2;
			internal const int Atomic = 3;
			internal const int Repeat = 4;
			internal const int Lookahead = 5;
			internal const int Capture = 6;
			internal const int Construct = 7;
			internal const int Completed = 8;
			internal const int RuleCapture = 9;
			internal const int Dead = 10;
			internal const int Recovery = 11;
			internal const int PendingRecovery = 12;
			internal const int Run = 13;

			/// <summary>
			/// The one way out a settled repetition keeps standing, in place of a
			/// <see cref="Choice"/> per turn.
			/// </summary>
			/// <remarks>
			/// Valid only while it is the loop's latest: the <see cref="Repeat"/> entry it
			/// points back to holds, in its rule-index field, where the last completed turn
			/// ended, and an exit whose own position no longer matches is history — popped
			/// past, never resumed. That is what turns a failure that used to resume one
			/// exit per completed turn, re-reading the suffix each time, into one that
			/// resumes a single exit and skips the rest.
			/// </remarks>
			internal const int LoopExit = 14;

			/// <summary>
			/// A completed turn of a counted repetition, standing where unwinding can see
			/// it.
			/// </summary>
			/// <remarks>
			/// The count in a <see cref="Repeat"/> entry is rewritten in place, and an
			/// in-place rewrite survives backtracking that the turn it counted does not:
			/// resume an alternative inside a completed turn and the body re-completes,
			/// counting the same turn twice — <c>X{2}</c> read two of a thing the input
			/// held one of. Popping this entry is what un-counts the turn, at the exact
			/// moment the parse abandons it.
			/// </remarks>
			internal const int TurnDone = 15;

			/// <summary>
			/// Where a capture began, standing where unwinding can take it away again.
			/// </summary>
			/// <remarks>
			/// A start kept in a variable is right for exactly as long as nothing opens the
			/// same capture between the opening and the close. Two things do: a rule that
			/// reaches itself, and a repetition whose next turn begins before a door inside
			/// the turn before it has been passed. Both leave the variable holding a start
			/// the parse has given back, and backtracking restores the arena and nothing
			/// else — so the start goes in the arena, and the close finds its own by
			/// counting these against the <see cref="Capture"/> entries that closed them,
			/// the way brackets are counted. Marking an opening closed in place would not
			/// do: an in-place rewrite survives backtracking that the close it recorded
			/// does not, which is the same thing <see cref="TurnDone"/> exists to avoid.
			/// </remarks>
			internal const int CaptureOpen = 16;

			/// <summary>A mark going up over what follows, and the one taking it down again.</summary>
			/// <remarks>
			/// Inert while the text is read: nothing dispatches on these and nothing restores
			/// anything when unwinding pops one — being gone <em>is</em> the restoration, and
			/// it is why a mark needs no save-and-restore of its own. What reads them is the
			/// walk that runs the factories once a derivation is accepted, over an arena that
			/// by then holds only what was accepted (§7.8).
			/// </remarks>
			internal const int StateSet = 17;

			/// <inheritdoc cref="StateSet"/>
			internal const int StateEnd = 18;
			/*TURN_KIND*/

			internal ParserEntry(
				int kind, int state, int position, int callIndex, int atomicIndex,
				int repeatIndex, int lookaheadIndex, int value, int ruleIndex = -1/*POWER_PARAMETER*/)
			{
				Kind        = kind;
				State       = state;
				Position    = position;
				CallIndex   = callIndex;
				AtomicIndex = atomicIndex;
				RepeatIndex = repeatIndex;
				LookaheadIndex = lookaheadIndex;
				Value       = value;
				RuleIndex   = ruleIndex;
				/*POWER_ASSIGNMENT*/
			}

			internal int Kind        { get; }
			internal int State       { get; }
			internal int Position    { get; }
			internal int CallIndex   { get; }
			internal int AtomicIndex { get; }
			internal int RepeatIndex { get; }
			internal int LookaheadIndex { get; }
			internal int Value       { get; }
			internal int RuleIndex   { get; }

			/// <summary>
			/// Whether the materializer links this entry into the chain of the call it was read
			/// in.
			/// </summary>
			/// <remarks>
			/// Not every kind keeps a call in <see cref="CallIndex"/> — the record of a repetition's
			/// turn keeps how many ties stood when the turn began — so the walk that links and the
			/// truncation that unlinks both ask this, rather than each its own list of kinds.
			/// </remarks>
			internal bool Linked
			{
				get { return Kind == Capture || Kind == RuleCapture || Kind == Construct || Kind == Recovery; }
			}
			/*POWER_PROPERTY*/
		}

		static partial void RentParser_DotGram(ref Parser_DotGram parser);
		static partial void ReturnParser_DotGram(Parser_DotGram parser);

		/// <summary>The last parser this thread used, kept for the next parse on it.</summary>
		/// <remarks>
		/// A parse allocates nothing it can help — the arena, the value table and the links
		/// are all grown once and reused — but that is only true of a parser that outlives
		/// the parse. Without this, every call built the whole machinery from nothing and
		/// grew the arena from empty by doubling, which for a parse of any size costs more
		/// than the parse.
		/// <para>
		/// One slot, taken out of the field while it is in use, so a parse reached from
		/// inside another — a guard that parses, a value that does — gets its own rather
		/// than sharing. A parser larger than <c>KeptEntries_DotGram</c> does not go in it, so a
		/// truly outsized input does not leave every thread holding its arena for
		/// ever. The bound is generous on purpose, and by measurement: at 4,096 an
		/// ordinary 12 KB document sat just over it, so every parse of it rebuilt the
		/// machinery — 1.13 ms and 3.8 MB against 0.85 ms and 315 KB kept, the difference
		/// being everything but the tree. Trimming the tables instead of dropping them
		/// was tried and measured slower than either: the trim is itself large-object
		/// allocation, once per parse. At 65,536 entries the retained machinery is a few
		/// megabytes — the working set of a parser whose documents are that size — and
		/// anything past it is the pathology the letting-go is for.
		/// </para>
		/// <para>
		/// What "let go" meant was thrown away, and that was a cliff rather than a bound: a
		/// document one entry past it rebuilt the whole machinery on every parse, growing it
		/// from nothing by doubling, so a third more input cost twenty times the memory
		/// (measured, 2026-09-19). An outsized parser now goes to <see cref="_largeParser"/>
		/// instead, held while this thread's work keeps wanting it and passed to the collector
		/// when it stops. Both halves matter: held, because a tight loop of large parses must
		/// reuse deterministically rather than when a collection happens not to have
		/// intervened, and an intermittent twentyfold jump is worse to diagnose than a
		/// reliable one; passed on, because the sentence above — no thread holds an outsized
		/// arena for ever — is still the rule.
		/// </para>
		/// </remarks>
		[global::System.ThreadStatic]
		static Parser_DotGram? _spareParser;

		/// <summary>Spares below the one slot, for parses reached from inside others; made the first time one is.</summary>
		[global::System.ThreadStatic]
		static Parser_DotGram?[]? _deeperParsers;

		[global::System.ThreadStatic]
		static int _deeperParserCount;

		const int KeptEntries_DotGram = 65536;

		/// <summary>A parser past <see cref="KeptEntries_DotGram"/>, kept while the work still wants it.</summary>
		[global::System.ThreadStatic]
		static Parser_DotGram? _largeParser;

		/// <summary>Parses in a row that did not use the room, each by its part of a round (a round counts 2^24); at <see cref="LargeParserIdle_DotGram"/> rounds it is let go of.</summary>
		[global::System.ThreadStatic]
		static long _largeParserIdle;

		/// <summary>And where it goes then: reachable until the memory is wanted elsewhere.</summary>
		[global::System.ThreadStatic]
		static global::System.WeakReference<Parser_DotGram>? _largeParserLetGo;

		/// <summary>Parses in a row that left most of the ordinary spare's room unused, counted the same way.</summary>
		[global::System.ThreadStatic]
		static long _spareParserIdle;

		/// <summary>And where the ordinary spare goes when it has been too big for too long.</summary>
		[global::System.ThreadStatic]
		static global::System.WeakReference<Parser_DotGram>? _spareParserLetGo;

		/// <summary>
		/// Eight is a claim rather than a taste: if eight parses in a row have not wanted the
		/// large arena, this thread's work has changed and the next parse is unlikely to want
		/// it either. Carrying it through a few small parses costs the memory this thread held
		/// a moment ago anyway; carrying it through a hundred would be hoarding.
		/// <para>
		/// Counted against the entry whose parse last used the room: a parse of that entry counts
		/// a whole round, and a parse of another entry - a part of a text read from a position after
		/// the whole of it - counts only its use against an eighth of the room, and at least one
		/// entry's worth, so such parses let the arena go once together they have used as much room
		/// as it holds. Each counts at least 1/512 of a round, so no more than 4,096 of them, however
		/// small, hold an arena however large (CSharpEmitter.Aged).
		/// </para>
		/// </summary>
		const int LargeParserIdle_DotGram = 8;

		/// <summary>The same count for the ordinary slot, read the same way.</summary>
		const int SpareParserIdle_DotGram = 8;

		static Parser_DotGram Recycled_DotGram(int entry)
		{
			var spare = _spareParser;

			if (spare != null)
				_spareParser = null;
			else if (_deeperParserCount > 0)
			{
				spare = _deeperParsers![--_deeperParserCount]!;
				_deeperParsers![_deeperParserCount] = null;
			}
			else if (_largeParser != null)
			{
				spare = _largeParser;
				_largeParser = null;
			}
			else if (_largeParserLetGo != null && _largeParserLetGo.TryGetTarget(out var letGo))
			{
				spare = letGo;
				_largeParserLetGo.SetTarget(null!);
			}
			else if (_spareParserLetGo != null && _spareParserLetGo.TryGetTarget(out var letGoSpare))
			{
				spare = letGoSpare;
				_spareParserLetGo.SetTarget(null!);
			}
			else
				return new Parser_DotGram { Renter = entry, Owner = entry };

			spare.Renter = entry;

			return spare;
		}

		static void Recycle_DotGram(Parser_DotGram parser)
		{
			var room = (long)parser.Entries.Capacity;
			var used = (long)parser.Entries.Used;

			if (room > KeptEntries_DotGram)
			{
				if (_largeParser != null && !ReferenceEquals(_largeParser, parser))
					(_largeParserLetGo ??= new global::System.WeakReference<Parser_DotGram>(_largeParser)).SetTarget(_largeParser);

				// The same question the ordinary slot asks below: is the room far larger than the
				// use. The bound decides which slot holds the arena, not whether to keep it.
				if (room <= 4L * used)
				{
					_largeParserIdle = 0;
					parser.Owner = parser.Renter;
				}
				else if ((_largeParserIdle += parser.Renter == parser.Owner ? 1L << 24 : global::System.Math.Max((global::System.Math.Min(room, LargeParserIdle_DotGram * (used + 1L)) << 24) / room, 1L << 15) + 1L) >= LargeParserIdle_DotGram << 24)
				{
					(_largeParserLetGo ??= new global::System.WeakReference<Parser_DotGram>(parser)).SetTarget(parser);
					_largeParser = null;
					_largeParserIdle = 0;

					return;
				}

				_largeParser = parser;

				return;
			}

			// The ordinary slot lets go by the rule the parked one uses. Room and use are the
			// list's own two numbers, which is as commensurable as it gets; four times and not
			// twice because a list grows by doubling, so one doubling is ordinary slack. Counted by
			// entry, as the parked slot is.
			if (room <= 4L * used)
			{
				_spareParserIdle = 0;
				parser.Owner = parser.Renter;
			}
			else if ((_spareParserIdle += parser.Renter == parser.Owner ? 1L << 24 : global::System.Math.Max((global::System.Math.Min(room, SpareParserIdle_DotGram * (used + 1L)) << 24) / room, 1L << 15) + 1L) >= SpareParserIdle_DotGram << 24)
			{
				(_spareParserLetGo ??= new global::System.WeakReference<Parser_DotGram>(parser)).SetTarget(parser);
				_spareParserIdle = 0;

				return;
			}

			if (_spareParser == null)
				_spareParser = parser;
			else if (_deeperParserCount < /*DEEPER*/)
				(_deeperParsers ??= new Parser_DotGram?[/*DEEPER*/])[_deeperParserCount++] = parser;
		}

		/// <summary>
		/// One line per step of the automaton, on standard error, when the build defines
		/// <c>DOTGRAM_STEPS</c> — nothing else to configure, and when it does not, the
		/// calls are removed at their sites, arguments and all.
		/// </summary>
		[global::System.Diagnostics.Conditional("DOTGRAM_STEPS")]
		static void Step_DotGram(string action, int state, int position, int arena)
		{
			global::System.Console.Error.WriteLine(
				".Gram " + action + " state=" + state.ToString(global::System.Globalization.CultureInfo.InvariantCulture) +
				" at " + position.ToString(global::System.Globalization.CultureInfo.InvariantCulture) +
				" arena=" + arena.ToString(global::System.Globalization.CultureInfo.InvariantCulture));
		}

		/// <summary>
		/// The same line with the rule it happened in and a window of the input around
		/// the position, the caret marking the position itself.
		/// </summary>
		[global::System.Diagnostics.Conditional("DOTGRAM_STEPS")]
		static void Step_DotGram(
			string action, int state, int position, int arena,
			global::System.ReadOnlySpan<char> text, string rule)
		{
			var from   = position > 16 ? position - 16 : 0;
			var to     = position + 16 < text.Length ? position + 16 : text.Length;
			var window =
				(from < position && position <= text.Length ? text.Slice(from, position - from).ToString() : "") +
				"^" +
				(position >= 0 && position < to ? text.Slice(position, to - position).ToString() : "");

			window = window
				.Replace("\r", "\\r")
				.Replace("\n", "\\n")
				.Replace("\t", "\\t");

			global::System.Console.Error.WriteLine(
				".Gram " + action + (rule.Length > 0 ? " in " + rule : "") +
				" state=" + state.ToString(global::System.Globalization.CultureInfo.InvariantCulture) +
				" at " + position.ToString(global::System.Globalization.CultureInfo.InvariantCulture) +
				" \"" + window + "\" arena=" + arena.ToString(global::System.Globalization.CultureInfo.InvariantCulture));
		}
		""";

	/// <summary>
	/// A table of its own for every type a rule's value can have.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One automaton serves every rule, so what completed at a position could be any of
	/// their types, and one table held them all — which is what <c>object?</c> is for, and
	/// what boxes every value that is a struct. A <c>: @int</c> inside a repetition pays for
	/// it once a turn.
	/// </para>
	/// <para>
	/// So each type gets its own array instead, indexed the same way, and the object table
	/// keeps only the mark that says a value is reachable and unbuilt — a reference either
	/// way, and never a value. Nothing is boxed on the way in, and nothing is cast on the way
	/// out. What it costs is an array per type rather than one, pooled with the parser and
	/// grown once.
	/// </para>
	/// </remarks>
	internal static string ParserRuntime(
		bool powers, bool caches, bool marks, IReadOnlyList<string> valueTypes, bool locating = false,
		bool explaining = false, bool turns = false, bool origin = false, bool originLines = false,
		IReadOnlyCollection<string>? engineTypes = null, bool holds = false)
	{
		var fields = new StringBuilder();
		var resize = new StringBuilder();
		var access = new StringBuilder();
		var reset  = new StringBuilder();
		var held   = 0;

		for (var i = 0; i < valueTypes.Count; i++)
		{
			// The file numbers every type of every machine, but only a machine that runs on this
			// parser reads a table of it: a type only methods carry gets no field here, and no
			// clear in Reset, which every reading of a lexical token's value pays for.
			if (engineTypes != null && !engineTypes.Contains(valueTypes[i]))
				continue;

			if (held++ > 0)
			{
				fields.Append('\n');
				resize.Append('\n');
				reset.Append('\n');
			}

			fields.Append(valueTypes[i]).Append("[] _values").Append(i)
				.Append(" = global::System.Array.Empty<").Append(valueTypes[i]).Append(">();");
			resize.Append("if (_values").Append(i).Append(".Length < count)\n\tglobal::System.Array.Resize(ref _values")
				.Append(i).Append(", global::System.Math.Max(count, _values").Append(i).Append(".Length * 2));");
			access.Append("internal ").Append(valueTypes[i]).Append("[] Materialization").Append(i)
				.Append("() { return _values").Append(i).Append("; }\n");

			// Cleared with the parser, not merely overwritten by the next parse: a pooled
			// parser that kept a typed table full of the previous document's values was
			// holding that document's whole tree alive from a thread-static field.
			reset.Append("global::System.MemoryExtensions.AsSpan(_values").Append(i)
				.Append(", 0, global::System.Math.Min(used, _values").Append(i).Append(".Length)).Clear();");
		}

		var runtime = ParserRuntimeTemplate
			.Replace("/*DEEPER*/", DeeperSpares.ToString(System.Globalization.CultureInfo.InvariantCulture))
			.Replace("/*POWER_PARAMETER*/", powers ? ", int power = 0" : "")
			.Replace("\t\t/*POWER_ASSIGNMENT*/\r\n", powers ? "\t\tPower       = power;\r\n" : "")
			.Replace("\t\t/*POWER_ASSIGNMENT*/\n", powers ? "\t\tPower       = power;\n" : "")
			.Replace("\t/*POWER_PROPERTY*/\r\n", powers ? "\tinternal int Power       { get; }\r\n" : "")
			.Replace("\t/*POWER_PROPERTY*/\n", powers ? "\tinternal int Power       { get; }\n" : "");

		runtime = CacheRuntime(runtime, "TYPED_FIELDS", fields.ToString(), held > 0);
		runtime = CacheRuntime(runtime, "TYPED_RESIZE", resize.ToString(), held > 0);
		runtime = CacheRuntime(runtime, "TYPED_ACCESS", access.ToString(), held > 0);
		runtime = CacheRuntime(runtime, "TYPED_RESET", reset.ToString(), held > 0);

		runtime = CacheRuntime(runtime, "CACHE_FIELD",
			"bool[] _built = global::System.Array.Empty<bool>();", caches);
		runtime = CacheRuntime(runtime, "CACHE_RESIZE",
			"if (_built.Length < count)\n\tglobal::System.Array.Resize(ref _built, global::System.Math.Max(count, _built.Length * 2));", caches);
		runtime = CacheRuntime(runtime, "CACHE_ACCESS",
			"internal bool[] Materialized() => _built;\n", caches);
		runtime = CacheRuntime(runtime, "CACHE_TRUNCATE",
			"internal void Truncate(int count, ParserArena_DotGram entries)\n{\n\tif (count < _valuesUsed)\n\t{\n\t\t// Descending, and checked against the arena rather than assumed: a link\n\t\t// prepended by the derivation being discarded may still be the head for\n\t\t// its call, and popping it here — the same order it was pushed in — is\n\t\t// what stops that call's chain from pointing at a slot the next\n\t\t// derivation through it is about to reuse for something else entirely.\n\t\t// Only an entry the materializer links is looked for in a chain, asked the\n\t\t// way the linking asks it: another kind may hold something other than a\n\t\t// call in its call field, and read as one it points past the table.\n\t\tfor (var i = _valuesUsed - 1; i >= count; i--)\n\t\t{\n\t\t\tvar entry = entries[i];\n\n\t\t\tif (entry.Linked && entry.CallIndex >= 0 && _linkHeads[entry.CallIndex] == i)\n\t\t\t\t_linkHeads[entry.CallIndex] = _linkNexts[i];\n\n\t\t\t_linkHeads[i] = -1;\n\t\t\t_linkNexts[i] = -1;\n\t\t}\n\n\t\tglobal::System.Array.Clear(_values, count, _valuesUsed - count);\n\t\tglobal::System.Array.Clear(_built, count, _valuesUsed - count);\n\n\t\t_valuesUsed = count;\n\t}\n\n\tif (count < LinkedUpTo)\n\t\tLinkedUpTo = count;\n}\n" +
			"internal void Reopen(int call, ParserArena_DotGram entries)\n{\n\t// A choice resumed inside a call that had returned opens that call again, and every\n\t// call it returned into: a value a guard built for one of them was built for the\n\t// reading being given up. An open call's callers are open too, so the walk stops there.\n\twhile (call >= 0 && entries[call].Kind == ParserEntry.Completed)\n\t{\n\t\tif (call < _built.Length)\n\t\t\t_built[call] = false;\n\n\t\tcall = entries[call].CallIndex;\n\t}\n}\n", caches);
		runtime = CacheRuntime(runtime, "CACHE_RESET",
			"global::System.MemoryExtensions.AsSpan(_built, 0, used).Clear();", caches);

		// What a construction the engine built where it was read threw, where the grammar says its constructions
		// may throw (Machine.BuildsInOrder): held in the value table where its value would be, marked built so
		// that nothing runs it again, and given back with the reading as a built value is. One at a time: while
		// one is held nothing more is built where it is read.
		runtime = CacheRuntime(runtime, "HELD_RUNTIME",
			"/// <summary>What a construction built where it was read threw, where its value would be.</summary>\n" +
			"internal sealed class Fault\n{\n" +
			"\tinternal readonly global::System.Runtime.ExceptionServices.ExceptionDispatchInfo Thrown;\n\n" +
			"\tinternal Fault(global::System.Exception thrown)\n\t{\n" +
			"\t\tThrown = global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(thrown);\n\t}\n}\n\n" +
			"int _heldAt = -1;\n\n" +
			"/// <summary>\n" +
			"/// What building the value at <paramref name=\"at\"/> threw, held there and marked built; what the walk had marked\n" +
			"/// from <paramref name=\"from\"/> on and not reached is unmarked, so that no later walk builds it unasked.\n" +
			"/// </summary>\n" +
			"internal void Hold(int at, int from, global::System.Exception thrown, int count)\n{\n" +
			"\tfor (var i = from; i < count; i++)\n" +
			"\t\tif (global::System.Object.ReferenceEquals(_values[i], this) && !_built[i])\n" +
			"\t\t\t_values[i] = null;\n\n" +
			"\t_values[at] = new Fault(thrown);\n" +
			"\t_built[at]  = true;\n" +
			"\t_heldAt     = at;\n}\n\n" +
			"/// <summary>The fault the reading still stands on, or null: one past the arena, or in a call opened again, went with its reading.</summary>\n" +
			"internal Fault? Held(int count)\n{\n" +
			"\tvar at = _heldAt;\n\n" +
			"\treturn at >= 0 && at < count && at < _valuesUsed && _built[at] && _values[at] is Fault fault ? fault : null;\n}\n", holds);
		runtime = CacheRuntime(runtime, "HELD_RESET", "_heldAt = -1;", holds);

		// Where the recovered elements of this parse are: counted on from one to the next.
		runtime = CacheRuntime(runtime, "LOCATED_FIELD", "internal Located_DotGram Located;", locating);
		runtime = CacheRuntime(runtime, "LOCATED_RESET", "Located = default;", locating);

		// Where the text the engine was handed begins in the input, for the values it locates
		// (Failure.Origin). Put back to nought with the parser, which a reading of a string reads.
		runtime = CacheRuntime(runtime, "ORIGIN_FIELD", "internal long Origin;", origin);
		runtime = CacheRuntime(runtime, "ORIGIN_RESET", "Origin = 0;", origin);
		runtime = CacheRuntime(runtime, "ORIGIN_LINES_FIELD", "internal int OriginLine;\ninternal int OriginColumn;\ninternal int OriginSkip;", originLines);
		runtime = CacheRuntime(runtime, "ORIGIN_LINES_RESET", "OriginLine = 0;\nOriginColumn = 0;\nOriginSkip = 0;", originLines);

		// A turn of a recovering repetition that can be read again inside its own element, as a
		// record of its own: what stood where it began and how far the enclosing reading of the
		// same repetition had got (Machine.Recovery.cs, Reenters). Popping it is what puts the
		// enclosing reading's count back.
		runtime = CacheRuntime(runtime, "TURN_KIND",
			"/// <summary>A turn of a recovering repetition read again inside its own element.</summary>\ninternal const int Turn = 19;", turns);

		// What each rejected element wanted where it stopped, by that place, until it is built.
		runtime = CacheRuntime(runtime, "EXPECTED_FIELD",
			"internal global::System.Collections.Generic.Dictionary<int, string[]?>? Expectations;", explaining);
		// Let go rather than cleared after a parse that rejected many: a dictionary cleared keeps
		// its room, and the pooled parser would hold it for every parse after (Ways.Return, the same).
		runtime = CacheRuntime(runtime, "EXPECTED_RESET",
			"if (Expectations != null && Expectations.Count > 64)\n\tExpectations = null;\nelse\n\tExpectations?.Clear();",
			explaining);

		// One int per arena slot, and it says two things without conflicting: at a `StateSet`
		// it is the mark that encloses it, and everywhere else the innermost mark standing
		// over it. Nothing else can sit at a `StateSet`'s own index, so the two readings
		// never meet — and that is what turns "which marks are in force here" from a scan
		// into following a chain. Not grown like the link tables: nothing is carried from
		// one materialization to the next.
		runtime = CacheRuntime(runtime, "MARK_FIELD",
			"int[] _marks = global::System.Array.Empty<int>();", marks);
		runtime = CacheRuntime(runtime, "MARK_RESIZE",
			"if (_marks.Length < count)\n\tglobal::System.Array.Resize(ref _marks, global::System.Math.Max(count, _marks.Length * 2));", marks);
		runtime = CacheRuntime(runtime, "MARK_ACCESS",
			"internal int[] MaterializationMarks() { return _marks; }", marks);

		return runtime;
	}

	static string CacheRuntime(string runtime, string marker, string replacement, bool caches)
	{
		foreach (var ending in new[] { "\r\n", "\n" })
		{
			var token = "/*" + marker + "*/";
			var at = runtime.IndexOf(token, StringComparison.Ordinal);

			if (at < 0)
				continue;

			var line = runtime.LastIndexOf('\n', at);
			var indent = runtime.Substring(line + 1, at - line - 1);
			var whole = indent + token + ending;

			if (runtime.IndexOf(whole, StringComparison.Ordinal) < 0)
				continue;

			var written = caches
				? indent + replacement.Replace("\n", ending + indent) + ending
				: "";

			return runtime.Replace(whole, written);
		}

		return runtime;
	}

	/// <summary>
	/// How many spares a pool keeps below its one slot: one for each parse that can be reached
	/// from inside another — a hole of an interpolated string, a guard or a value that parses —
	/// before a deeper one allocates its own.
	/// </summary>
	/// <remarks>
	/// The slot is the pool as it always was, and a grammar nothing re-enters never touches
	/// more: a spare comes back to an empty slot, so the array below it is never made. What
	/// each pool keeps is bounded as before, per spare, so a thread holds at most one more
	/// than this many of each.
	/// </remarks>
	internal const int DeeperSpares = 3;

	/// <summary>
	/// A pool of one type's spares for a class written with a <see cref="StringBuilder"/>:
	/// its fields and <c>Rent</c>, at one tab of indent. <see cref="Spared"/> puts one back.
	/// </summary>
	internal static void Spares(StringBuilder text, string type, bool releases)
	{
		text.Append("\t[global::System.ThreadStatic]\n\tstatic ").Append(type).Append("? _spare;\n\n");
		text.Append("\t/// <summary>Spares below the one slot, for parses reached from inside others; made the first time one is.</summary>\n");
		text.Append("\t[global::System.ThreadStatic]\n\tstatic ").Append(type).Append("?[]? _deeper;\n\n");
		text.Append("\t[global::System.ThreadStatic]\n\tstatic int _deeperCount;\n\n");
		text.Append("\t/// <summary>A store past the bound, kept while this thread's work still wants it.</summary>\n");
		text.Append("\t[global::System.ThreadStatic]\n\tstatic ").Append(type).Append("? _large;\n\n");
		if (releases)
		{
			text.Append("\t/// <summary>Parses in a row that did not use the room, each by its part of a round (a round counts 2^24); at <c>LargeIdle</c> rounds it is let go of.</summary>\n");
			text.Append("\t[global::System.ThreadStatic]\n\tstatic long _largeIdle;\n\n");
		}
		text.Append("\t/// <summary>And where it goes then: reachable until the memory is wanted elsewhere.</summary>\n");
		text.Append("\t[global::System.ThreadStatic]\n\tstatic global::System.WeakReference<").Append(type).Append(">? _largeLetGo;\n\n");
		if (releases)
		{
			text.Append("\t/// <summary>Parses in a row that left most of the ordinary spare's room unused, counted the same way.</summary>\n");
			text.Append("\t[global::System.ThreadStatic]\n\tstatic long _spareIdle;\n\n");
			text.Append("\t/// <summary>And where the ordinary spare goes when it has been too big for too long.</summary>\n");
			text.Append("\t[global::System.ThreadStatic]\n\tstatic global::System.WeakReference<").Append(type).Append(">? _spareLetGo;\n\n");
		}
		text.Append("\t/// <summary>\n");
		text.Append("\t/// Eight is a claim rather than a taste: if eight parses in a row have not wanted\n");
		text.Append("\t/// the room a slot holds - the large store, or an ordinary spare far bigger than\n");
		text.Append("\t/// the parses that keep coming - this thread's work has changed and the next parse is unlikely\n");
		text.Append("\t/// to want it either. Carrying it through a few small parses costs the memory this\n");
		text.Append("\t/// thread held a moment ago anyway; carrying it through a hundred would be hoarding.\n");
		text.Append("\t///\n");
		text.Append("\t/// Counted where a parse ENDS, against what that parse USED. At the rental it\n");
		text.Append("\t/// could never arrive: a rental that takes the kept store zeroes the count, and\n");
		text.Append("\t/// with no ordinary spare - the state right after a large parse - every rental\n");
		text.Append("\t/// takes it. Against CAPACITY it could never arrive either: a store comes back\n");
		text.Append("\t/// as large as it was grown, whatever the document was.\n");
		text.Append("\t///\n");
		text.Append("\t/// And counted against the entry whose parse last used the room: a parse of THAT\n");
		text.Append("\t/// entry counts a whole round, so the same reading shrunk for good lets the store go\n");
		text.Append("\t/// at the eighth, and a parse of ANOTHER entry counts only its share of one, and\n");
		text.Append("\t/// never less than 1/512 of one: no more than 4,096 such parses hold a store (Aged).\n");
		text.Append("\t/// Counted whole, the readings of another entry - the parts of a text read from a\n");
		text.Append("\t/// position after the whole of it, the way a Markdown leaf's link tails are - aged a\n");
		text.Append("\t/// store they could never have wanted, and the next whole reading built it again\n");
		text.Append("\t/// whenever a collection had come between.\n");
		text.Append("\t/// </summary>\n");
		if (releases)
			text.Append("\tconst int LargeIdle = 8;\n\n");
		if (releases)
		{
			text.Append("\t/// <summary>The same count for the ordinary slot, read the same way.</summary>\n");
			text.Append("\tconst int SpareIdle = 8;\n\n");
		}
		text.Append("\t/// <summary>The entry the parse holding this store was rented by: a number of the form it was read in (Machine.EntryNumber).</summary>\n");
		text.Append("\tinternal int Renter;\n\n");
		text.Append("\t/// <summary>The entry whose parse last used the room, or that made the store: its parses age it by whole rounds.</summary>\n");
		text.Append("\tinternal int Owner;\n\n");
		text.Append("\tinternal static ").Append(type).Append(" Rent(int entry)\n\t{\n\t\tvar spare = _spare;\n\n");
		text.Append("\t\tif (spare != null)\n\t\t\t_spare = null;\n");
		text.Append("\t\telse if (_deeperCount > 0)\n\t\t{\n\t\t\tspare = _deeper![--_deeperCount]!;\n\t\t\t_deeper![_deeperCount] = null;\n\t\t}\n");
		text.Append("\t\telse if (_large != null)\n\t\t{\n\t\t\tspare = _large;\n\t\t\t_large = null;\n\t\t}\n");
		text.Append("\t\telse if (_largeLetGo != null && _largeLetGo.TryGetTarget(out var letGo))\n\t\t{\n");
		text.Append("\t\t\tspare = letGo;\n\t\t\t_largeLetGo.SetTarget(null!);\n\t\t}\n");
		if (releases)
		{
			text.Append("\t\telse if (_spareLetGo != null && _spareLetGo.TryGetTarget(out var letGoSpare))\n\t\t{\n");
			text.Append("\t\t\tspare = letGoSpare;\n\t\t\t_spareLetGo.SetTarget(null!);\n\t\t}\n");
		}
		text.Append("\t\telse\n\t\t\treturn new ").Append(type).Append(" { Renter = entry, Owner = entry };\n\n");
		text.Append("\t\tspare.Renter = entry;\n\n");
		text.Append("\t\treturn spare;\n\t}\n\n");
	}

	/// <summary>
	/// Where a store too large for the ordinary slot goes: held while this thread's work keeps
	/// wanting it, and handed to the collector once it does not.
	/// </summary>
	/// <remarks>
	/// Written by <see cref="Spares"/>'s <c>Rent</c> and by the caller's <c>Return</c>, which
	/// owns the test of what "too large" means for its own arrays. Throwing it away instead —
	/// which is what this did until 2026-09-19 — made a bound into a cliff: a document one
	/// element past it grew the whole store again on every parse, so a third more input cost
	/// twenty times the memory. Handing it to <c>ArrayPool&lt;T&gt;.Shared</c> is not the
	/// alternative it looks like: that pool's largest kept array is 2^20 elements, the same
	/// number this bound is written in, so it declines exactly these arrays.
	/// </remarks>
	internal static void Outsized(StringBuilder text, string type, string store, string? room, string? used)
	{
		text.Append("\t\t{\n");

		if (room is not null && used is not null)
		{
		text.Append("\t\t\t// The same question the ordinary slot asks below: is the room far larger than\n");
		text.Append("\t\t\t// the use. The bound decides WHICH slot holds the store; it does not decide\n");
		text.Append("\t\t\t// whether to keep it. This read the parse's use against the BOUND until\n");
		text.Append("\t\t\t// 2026-09-21, and for a dense store the two are not the same quantity: the\n");
		text.Append("\t\t\t// room counts three hundred value tables and the use counted only records, so\n");
		text.Append("\t\t\t// a parse that had just filled a seventeen-megabyte store read as idle and the\n");
		text.Append("\t\t\t// eighth STEADY parse of the same document threw the store away and rebuilt it.\n");
			Aged(text, "\t\t\t", "_largeIdle", "LargeIdle", store, room, used);
			text.Append("\t\t\t{\n");
			text.Append("\t\t\t\t(_largeLetGo ??= new global::System.WeakReference<").Append(type).Append(">(").Append(store).Append(")).SetTarget(").Append(store).Append(");\n");
			text.Append("\t\t\t\t_large = null;\n\t\t\t\t_largeIdle = 0;\n\n");
			text.Append("\t\t\t\treturn;\n\t\t\t}\n\n");
		}
		text.Append("\t\t\tif (_large != null && !ReferenceEquals(_large, ").Append(store).Append("))\n");
		text.Append("\t\t\t\t(_largeLetGo ??= new global::System.WeakReference<").Append(type).Append(">(_large)).SetTarget(_large);\n\n");
		text.Append("\t\t\t_large = ").Append(store).Append(";\n\n\t\t\treturn;\n\t\t}\n\n");
	}

	/// <summary>The last lines of a <c>Return</c> written by <see cref="Spares"/>: the store goes back.</summary>
	/// <remarks>
	/// <paramref name="room"/> and <paramref name="used"/> are this pool's room and the part of it
	/// the parse that has just ended used, in one unit, and they are what gives the ordinary slot a
	/// release at all (<see cref="Aged"/>).
	/// <see langword="null"/> where the pool holds nothing whose use it can read - and then no
	/// release is written, rather than one whose condition is a constant. A constant condition
	/// is unreachable code in the consumer's build (CS0162), and two fields nothing assigns.
	/// The bound above governs what may be <b>parked</b>; until this, nothing governed what was
	/// <b>kept</b>, so a store grown once for a large document sat in the ordinary slot for the
	/// life of the thread. That residue is what a retained-bytes readout still showed with the
	/// bound and the parked slot's release both in place: 8.5 MB of one store in _spare.
	/// </remarks>
	internal static void Spared(StringBuilder text, string type, string store, string? room, string? used)
	{
		if (room is not null && used is not null)
		{
			text.Append("\t\t// The ordinary slot lets go by the same rule as the parked one: counted where a\n");
			text.Append("\t\t// parse ENDS, against what that parse USED and by which entry. At the rental it could\n");
			text.Append("\t\t// not arrive, for the reason written above LargeIdle. And it is let go of WEAKLY, so a\n");
			text.Append("\t\t// thread that wants the room straight back still gets it, while one that does not has\n");
			text.Append("\t\t// stopped holding it against everybody else.\n");
			Aged(text, "\t\t", "_spareIdle", "SpareIdle", store, room, used);
			text.Append("\t\t{\n");
			text.Append("\t\t\t(_spareLetGo ??= new global::System.WeakReference<").Append(type).Append(">(").Append(store).Append(")).SetTarget(").Append(store).Append(");\n");
			text.Append("\t\t\t_spareIdle = 0;\n\n\t\t\treturn;\n\t\t}\n\n");
		}

		text.Append("\t\tif (_spare == null)\n\t\t\t_spare = ").Append(store).Append(";\n");
		text.Append("\t\telse if (_deeperCount < ").Append(DeeperSpares).Append(")\n");
		text.Append("\t\t\t(_deeper ??= new ").Append(type).Append("?[").Append(DeeperSpares).Append("])[_deeperCount++] = ").Append(store).Append(";\n");
	}

	/// <summary>
	/// The test a slot's count is kept by, as far as the <c>if</c> whose branch lets the store go:
	/// a parse that used a quarter of the room or more starts the count again and makes its entry
	/// the store's owner; one that used less adds a round to it, or its share of one; at
	/// <paramref name="limit"/> rounds the branch is taken.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A round counts 2^24, whatever the store: the count is the slot's and the stores returned to
	/// it differ in size. A parse of the entry that owns the store adds a whole round, so a workload
	/// that has shrunk for good lets the store go at the <paramref name="limit"/>th parse, and a
	/// store grown once by a huge reading is not kept through a run of small ones of the same
	/// reading. A parse of ANOTHER entry adds its part of one: its use against an eighth of the room
	/// (the use and one more, times the limit, never more than the room), and one count more, so that
	/// no parse adds nothing. A run of such parses lets the store go only once they have used,
	/// between them, about as much room as it holds, when building it again costs no more than they
	/// did - or once there have been 4,096 of them, whichever comes first: a part is never less than
	/// 1/512 of a round (2^15 of the count). Without that floor the tiniest readings after a huge one
	/// held its store through millions of parses (a tape of half a million tokens through nearly three
	/// million readings of <c>x + 1</c>), memory no reading of the thread used; with it, a store is
	/// built again at most once in 4,096 foreign parses, when a collection has come between, which
	/// costs each of them a 512th of the store. Counted whole, as the pools did until 2027-01, those
	/// aged the store by parses that could never have wanted it: a host reading a text whole and
	/// then parts of it from a position (a positional entry, the way a Markdown leaf's link tails
	/// are read after the leaf) had its store handed to the collector by the eighth part, and the
	/// next whole reading built it again whenever a collection had come between - the same reading
	/// cost 1.6 MB or 39 MB.
	/// </para>
	/// <para>
	/// The owner is the entry of the last parse that used the room (the branch that starts the
	/// count again), and the one that made the store before any has; the renter is stamped at the
	/// rental, so a store handed back somewhere other than where its entry ends - a cutting kept
	/// for the next reading, an arena returned in a <c>finally</c> - is still counted by who
	/// rented it. An entry is a number of the form a reading took (Machine.EntryNumber), written
	/// into the rental as a constant.
	/// </para>
	/// <para>
	/// <paramref name="room"/> and <paramref name="used"/> are of type <see langword="long"/> and
	/// each reads as one operand: a local, a cast or a parenthesised sum.
	/// </para>
	/// </remarks>
	internal static void Aged(StringBuilder text, string indent, string count, string limit, string store, string room, string used)
	{
		text.Append(indent).Append("if (").Append(room).Append(" <= 4L * ").Append(used).Append(")\n");
		text.Append(indent).Append("{\n");
		text.Append(indent).Append('\t').Append(count).Append(" = 0;\n");
		text.Append(indent).Append('\t').Append(store).Append(".Owner = ").Append(store).Append(".Renter;\n");
		text.Append(indent).Append("}\n");
		text.Append(indent).Append("else if ((").Append(count).Append(" += ").Append(store).Append(".Renter == ").Append(store).Append(".Owner ? 1L << 24 : global::System.Math.Max((global::System.Math.Min(")
			.Append(room).Append(", ").Append(limit).Append(" * (").Append(used).Append(" + 1L)) << 24) / ").Append(room).Append(", 1L << 15) + 1L) >= ")
			.Append(limit).Append(" << 24)\n");
	}

	/// <summary>How a store whose walk keeps an index grows it: the index is carried over, the pending list need not be.</summary>
	const string IndexedGrowth =
		"\t\t\tvar starts = new int[Live.Length];\n" +
		"\t\t\tglobal::System.Array.Copy(Starts, starts, Starts.Length);\n" +
		"\t\t\tStarts  = starts;\n" +
		"\t\t\tPending = new int[Live.Length];\n";

	/// <summary>
	/// And the longest of the arrays indexed by record — the flags and the maps every walk reads —
	/// which are as long as the log, not as the values of one type.
	/// </summary>
	const int RecordsKept = 1048576;

	/// <summary>
	/// From how many marked tables a store keeps a list of the ones a parse wrote, for
	/// <c>Return</c> to empty those alone (<see cref="DirectValuesClass"/>, <c>Machine.DirectMark</c>).
	/// </summary>
	/// <remarks>
	/// Below it a test of every table's mark is cheaper than a dispatch per table written: a
	/// store of eleven tables that writes most of them on an ordinary parse read a few per
	/// cent slower with the list. Above it the tests are the cost — three hundred of them on
	/// every return of SQL:2023's store, whatever the parse wrote.
	/// </remarks>
	internal const int ListedTables = 32;

	internal static string DirectValuesClass(IReadOnlyList<string> valueTypes, string? stateType = null, bool dense = false, bool adaptive = false, bool markPositions = false, bool indexed = false)
	{
		var text = new StringBuilder();

		text.Append("sealed class DirectValues_DotGram\n{\n");

		for (var i = 0; i < valueTypes.Count; i++)
			if (adaptive)
				text.Append("\tinternal ValueTable<").Append(valueTypes[i]).Append("> V").Append(i)
					.Append(" = new ValueTable<").Append(valueTypes[i]).Append(">(16);\n");
			else
				text.Append("\tinternal Held_DotGram<").Append(valueTypes[i]).Append(">[] V").Append(i)
					.Append(" = new Held_DotGram<").Append(valueTypes[i]).Append(">[16];\n");

		text.Append("\tinternal bool[] Live   = new bool[16];\n");
		text.Append("\tinternal int[]  Starts = new int[16];\n");
		text.Append("\tinternal bool[] Built  = new bool[16];\n");

		// Where a walk follows the references down from its root rather than listing the log
		// (Machine.Direct.Values.cs): `Starts` is then where every record begins, by its number,
		// kept from one walk to the next for the records below `Indexed`, and `Pending` is the
		// records the walk has reached and is to build.
		if (indexed)
		{
			text.Append("\tinternal int[]  Pending = new int[16];\n");
			text.Append("\tinternal int Indexed;\n");
			text.Append("\tinternal int IndexedAt;\n");
		}

		if (stateType is not null)
		{
			text.Append("\tinternal ").Append(stateType).Append("[] MarkState = new ").Append(stateType).Append("[8];\n");

			// Where each of them was placed, for a factory that names `parserMarks` (§7.8).
			if (markPositions)
				text.Append("\tinternal int[] MarkAt = new int[8];\n");
		}

		if (dense)
		{
			for (var i = 0; i < valueTypes.Count; i++)
				text.Append("\tinternal int N").Append(i).Append(";\n");

			// What the value tables hold between them, kept as they grow rather than
			// summed when it is read: there are three hundred of them for SQL:2023, and
			// the cost of reading three hundred lengths on every return is the reason the
			// bound below used not to count them at all.
			text.Append("\t/// <summary>The value tables' capacity between them, carried rather than counted.</summary>\n");
			text.Append("\tinternal long Tables = ").Append(valueTypes.Count * 16).Append(";\n");
		}

		// A dense table carries a count of what it holds and an adaptive one its high-water
		// mark, so Return empties each to what was written in it; and where there are many
		// tables, a list of the ones written this parse, so that Return reads nothing of the
		// rest. It used to test every table's mark: three hundred loads and branches on every
		// return of SQL:2023's store, a third of a one-token parse. A table joins the list once
		// a parse, where its mark leaves zero, so the list is as long as the tables at most.
		var marked = dense || adaptive;
		var listed = marked && valueTypes.Count >= ListedTables;

		if (listed)
		{
			text.Append("\t/// <summary>The tables this parse has written, each once, in the order of their first value.</summary>\n");
			text.Append("\tinternal int[] Written = new int[").Append(valueTypes.Count).Append("];\n");
			text.Append("\tinternal int WrittenCount;\n");
		}

		text.Append("\tint _used;\n\n");
		Spares(text, "DirectValues_DotGram", releases: true);
				var capacities = dense
			? new List<string> { "values.Live.Length", "values.Starts.Length", "values.Built.Length", "values.Tables" }
			: Enumerable.Range(0, valueTypes.Count).Select(i => "values.V" + i + ".Length")
				.Concat(new[] { "values.Live.Length", "values.Starts.Length", "values.Built.Length" }).ToList();
		if (indexed)
			capacities.Add("values.Pending.Length");
		if (stateType is not null)
			capacities.Add("values.MarkState.Length");
		if (stateType is not null && markPositions)
			capacities.Add("values.MarkAt.Length");
		// The room the release reads, in records (Spared, below, says why not the whole store's).
		const string Room = "(long)values.Live.Length";

text.Append("\tinternal static void Return(DirectValues_DotGram values)\n\t{\n");
		// Taken before the emptying below, which zeroes it. Every table the bound counts
		// is indexed by the record, so the room a parse used is its count of records once
		// per table - the same sum the bound is read from, with use in place of length.
		text.Append("\t\tvar rows = values._used;\n\n");

		// What empties one marked table: to its count, or to its high-water mark. Emptied, never
		// replaced: what a table holds goes, the room it holds it in stays. Replacing it was
		// the cliff the bound below now answers.
		string Emptied(int i)
		{
			return dense
				? $"global::System.Array.Clear(values.V{i}, 0, global::System.Math.Min(values.N{i}, values.V{i}.Length)); values.N{i} = 0;"
				: $"values.V{i}.Clear(values.V{i}.High); values.V{i}.High = 0;";
		}

		if (listed)
		{
			// Only the tables the parse wrote, by the list it kept of them.
			text.Append("\t\tfor (var written = 0; written < values.WrittenCount; written++)\n");
			text.Append("\t\t\tswitch (values.Written[written])\n\t\t\t{\n");

			for (var i = 0; i < valueTypes.Count; i++)
				text.Append("\t\t\t\tcase ").Append(i).Append(": ").Append(Emptied(i)).Append(" break;\n");

			text.Append("\t\t\t}\n\n");
			text.Append("\t\tvalues.WrittenCount = 0;\n");
		}
		else if (marked)
			// Few tables: a test of each mark is cheaper than a dispatch per table written.
			for (var i = 0; i < valueTypes.Count; i++)
			{
				text.Append("\t\tif (").Append(dense ? $"values.N{i}" : $"values.V{i}.High").Append(" > 0)\n\t\t{\n");
				text.Append("\t\t\t").Append(Emptied(i).Replace("; ", ";\n\t\t\t")).Append('\n');
				text.Append("\t\t}\n");
			}
		else
			for (var i = 0; i < valueTypes.Count; i++)
				text.Append("\t\tglobal::System.Array.Clear(values.V").Append(i).Append(", 0, global::System.Math.Min(values._used, values.V").Append(i).Append(".Length));\n");

		if (dense)
			text.Append("\t\tif (values._used > 0)\n\t");
		text.Append("\t\tglobal::System.Array.Clear(values.Built, 0, global::System.Math.Min(values._used, values.Built.Length));\n");

		text.Append("\t\tvalues._used = 0;\n");

		if (indexed)
		{
			text.Append("\t\tvalues.Indexed   = 0;\n");
			text.Append("\t\tvalues.IndexedAt = 0;\n");
		}

		// After the tables are emptied and not before. The branch below returns, so a store
		// that goes past the bound never reaches any line after it - and a store parked with
		// its tables still full held every value of the last parse for as long as the thread
		// held the store: eight rentals in the slot, and a weak reference after that. Kept
		// capacity is what the bound is for; kept contents were never part of it.
		//
		// A dense store carries its value tables' capacity rather than summing three hundred
		// lengths here. It did neither at first, and counted only the record tables - a bound
		// blind to nine tenths of what it guarded, so a store holding twenty megabytes of
		// values read as small and was kept for the life of the thread.
				text.Append("\n\t\t// Past the bound the store is not thrown away - that was a cliff\n");
		text.Append("\t\t// and not a bound - it is kept while the work keeps wanting it, and handed\n");
		text.Append("\t\t// to the collector once it stops (CSharpEmitter.Outsized). It is emptied\n");
		text.Append("\t\t// first, above: what is kept is the room, never what was built in it.\n");
		text.Append("\t\tif (0L + ").Append(string.Join(" + ", capacities)).Append(" > 1048576)\n");
		Outsized(text, "DirectValues_DotGram", "values", Room, "rows");

		// Read off the RECORD tables and not off the whole store. Every table here is indexed
		// by the record, and Live grows by doubling to hold them, so Live.Length against this
		// parse's record count is room against use in one unit. The whole store is not that: a
		// dense one carries three hundred value tables, each grown to the largest record index
		// written IN IT, so their capacities sum to several times the record count even when
		// every one of them fits perfectly - and a test of total room against total use would
		// fire on a store that is exactly the right size.
		//
		// Four times and not twice, and the factor is the allocator's own. A table grows to
		// Math.Max(count, Length * 2), so a store serving a steady workload sits anywhere
		// between once and twice what that workload needs: ONE doubling is ordinary slack and
		// releasing it would demote the spare of every steady parse in the world. TWO doublings
		// cannot be reached by slack - only by a workload that has actually shrunk - which is
		// the change this release exists to notice.
		Spared(text, "DirectValues_DotGram", "values", Room, "rows");
		text.Append("\t}\n\n");
		text.Append("\t/// <summary>Room for a value at every index below the count; what was built stays built.</summary>\n");
		text.Append("\tinternal void Room(int count, bool live = true").Append(dense ? ", bool dense = false" : "").Append(", int from = 0)\n\t{\n\t\tif (").Append(dense ? "!dense && " : "").Append("count > _used) _used = count;\n");
		if (dense)
			text.Append("\t\tif (Live.Length < count)\n\t\t{\n\t\t\tLive = new bool[global::System.Math.Max(count, Live.Length * 2)];\n")
				.Append(indexed ? IndexedGrowth : "\t\t\tStarts = new int[Live.Length];\n")
				.Append("\t\t}\n\t\telse if (live && count > from) global::System.Array.Clear(Live, from, count - from);\n");
		else
			text.Append("\t\tif (Live.Length < count)\n\t\t{\n\t\t\tLive   = new bool[global::System.Math.Max(count, Live.Length * 2)];\n")
				.Append(indexed ? IndexedGrowth : "\t\t\tStarts = new int[Live.Length];\n")
				.Append("\t\t\tvar built = new bool[Live.Length];\n\t\t\tglobal::System.Array.Copy(Built, built, Built.Length);\n\t\t\tBuilt  = built;\n\t\t}\n\t\telse if (live && count > from)\n\t\t\tglobal::System.Array.Clear(Live, from, count - from);\n");

		if (dense)
		{
			// The marks are raised where a value is stored, not here: making room for a record
			// in every table says nothing about which tables the walk will write.
			// Nor are the tables made long here: a machine that writes by record grows the table
			// it writes, where it writes (Machine.DirectGrow), so that a type nothing wrote that
			// far is not as long as the log.
			text.Append("\t\tif (dense) return;\n\t\tif (Built.Length < count) global::System.Array.Resize(ref Built, Live.Length);\n");
		}

		for (var i = 0; i < valueTypes.Count && !dense; i++)
			if (adaptive)
				text.Append("\t\tif (V").Append(i).Append(".First.Length < count && V").Append(i).Append(".First.Length < 256) V").Append(i).Append(".Room(count);\n");
			else
				text.Append("\t\tif (V").Append(i).Append(".Length < count)\n\t\t\tglobal::System.Array.Resize(ref V").Append(i)
					.Append(", global::System.Math.Max(count, V").Append(i).Append(".Length * 2));\n");

		text.Append("\t}\n");

		if (listed)
		{
			// The mark a record-indexed write into this store raises, and the list it joins
			// the first time (Machine.DirectMark): the same two writes Add makes below, for a
			// machine that writes by record rather than by appending.
			text.Append("\t/// <summary>A value written at <paramref name=\"slot\"/> of a table: raises the table's mark past it, and lists the table where the mark was zero.</summary>\n");
			text.Append("\tinternal void Wrote(int table, ref int mark, int slot)\n\t{\n");
			text.Append("\t\tif (slot < mark) return;\n");
			text.Append("\t\tif (mark == 0) Written[WrittenCount++] = table;\n");
			text.Append("\t\tmark = slot + 1;\n\t}\n");
		}

		if (dense)
			for (var i = 0; i < valueTypes.Count; i++)
			{
				text.Append("\tinternal int Add").Append(i).Append("(int record)\n\t{\n");
				text.Append("\t\tvar index = N").Append(i).Append("++;\n");
				if (listed)
					text.Append("\t\tif (index == 0) Written[WrittenCount++] = ").Append(i).Append(";\n");
				text.Append("\t\tif (index == V").Append(i).Append(".Length)\n\t\t{\n");
				text.Append("\t\t\tvar was = V").Append(i).Append(".Length;\n");
				text.Append("\t\t\tglobal::System.Array.Resize(ref V").Append(i).Append(", global::System.Math.Max(16, index * 2));\n");
				text.Append("\t\t\tTables += V").Append(i).Append(".Length - was;\n\t\t}\n\n");
				text.Append("\t\tStarts[record] = index;\n\t\treturn index;\n\t}\n");

				// The table a record-indexed write reaches past, grown to reach it.
				text.Append("\tinternal Held_DotGram<").Append(valueTypes[i]).Append(">[] Grow").Append(i).Append("(int record)\n\t{\n");
				text.Append("\t\tvar was = V").Append(i).Append(".Length;\n");
				text.Append("\t\tglobal::System.Array.Resize(ref V").Append(i).Append(", global::System.Math.Max(record + 1, V").Append(i).Append(".Length * 2));\n");
				text.Append("\t\tTables += V").Append(i).Append(".Length - was;\n");
				text.Append("\t\treturn V").Append(i).Append(";\n\t}\n");
			}
		text.Append("}\n\n");

		text.Append("/// <summary>One value in a table, in a struct so that storing it asks nothing.</summary>\n");
		text.Append("#pragma warning disable CS0649 // a table nothing writes still declares the field\n");
		text.Append("struct Held_DotGram<T>\n{\n\tinternal T Value;\n}\n");
		text.Append("#pragma warning restore CS0649\n");
		if (adaptive) text.Append(AdaptiveValuesSupport);

		return text.ToString().Replace("\n", Lines.Ending);
	}

	/// <summary>The out-of-band channel a <c>recover</c> without a <c>=&gt;</c> reports on.</summary>
	internal const string RecoveredMethod = "OnRecovered";

	/// <summary>
	/// What §8.3 promises a grammar that has no type to spare: the broken element is
	/// dropped from the sequence and reported here instead.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A <c>partial void</c> of the classic kind — C# 3, so nothing is assumed about the
	/// consumer's language version, and unlike the C# 9 form an implementation is
	/// optional. Where there is none the compiler removes the declaration, every call to
	/// it, <b>and everything in the argument lists</b>: the element's text is never
	/// materialized, its line is never counted, and a feed of a hundred million records
	/// pays nothing for a channel nobody listens on.
	/// </para>
	/// <para>
	/// One hook per host class rather than per rule, which is why it is told which rule
	/// rejected the element. Emitted always for a grammar that recovers without a
	/// <c>=&gt;</c>, so what the consumer compiles never depends on how it was built.
	/// </para>
	/// </remarks>
	internal static readonly string RecoveredHook = PublicDocs.Linked("""
		/// <summary>
		/// Called for each element a recovering repetition could not read
		/// (<see href="{{docs:syntax.md#83-what-a-parse-hands-back}}">docs/syntax.md §8.3</see>).
		/// Implement it in your own half of this class to be told; leave it alone and every call
		/// to it, arguments included, is removed at compile time.
		/// </summary>
		/// <param name="rule">The rule the element should have been.</param>
		/// <param name="text">The input it covered, up to where the parse picked up again.</param>
		/// <param name="position">Where it started, as an offset from the beginning.</param>
		/// <param name="line">Which line it started on, counting from 1.</param>
		/// <param name="column">How far into that line, counting from 1.</param>
		/// <param name="ordinal">Which element of the repetition it was, counting rejected ones, from 0.</param>
		/// <param name="message">Why it was rejected.</param>
		static partial void OnRecovered(
			string rule, string text, long position, int line, int column, int ordinal, string message);
		""");

	/// <summary>
	/// Where a position is, for a person. Emitted once per class, and only for a grammar
	/// whose <c>recover</c> asked to be told (§8.2).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Both from 1, which is where an editor starts counting and therefore where a message
	/// a person will act on has to. <c>\r\n</c> needs no case of its own: the line ends at
	/// the <c>\n</c>, and the <c>\r</c> before it is the last column of the line it ends.
	/// </para>
	/// <para>
	/// Two functions rather than one method with two <c>out</c> parameters, because both
	/// are used as <b>arguments</b>. A call to an unimplemented <c>partial void</c> is
	/// removed along with everything in its argument list, so an out-of-band report nobody
	/// listens for costs neither of these scans. A statement before the call would have
	/// survived the erasure and scanned anyway.
	/// </para>
	/// </remarks>
	internal const string LocateHelper = """
		/// <summary>
		/// Which line a position is on and how far into it, both from 1, counted on from the
		/// last position asked about rather than from the start of the input.
		/// </summary>
		/// <remarks>
		/// A walk asks in the order the input was read, so each question costs what lies
		/// between it and the one before: a parse that asks about every bad line of a feed pays
		/// for the feed once, where counting from the start paid for it once a line. Asked about
		/// a place behind, it counts back over the distance, never from the start again.
		/// </remarks>
		struct Located_DotGram
		{
			int _at;
			int _lines;
			int _start;

			public int LineAt(global::System.ReadOnlySpan<char> text, int position)
			{
				Move(text, position);

				return _lines + 1;
			}

			public int ColumnAt(global::System.ReadOnlySpan<char> text, int position)
			{
				Move(text, position);

				return position - _start + 1;
			}

			// A line ends where `eol` ends one: at `\r\n`, `\n` or `\r`. A `\r` counts, and a `\n`
			// counts unless it closes a `\r\n`, which the `\r` already counted.
			void Move(global::System.ReadOnlySpan<char> text, int position)
			{
				if (position >= _at)
				{
					for (; _at < position; _at++)
					{
						var c = text[_at];

						if (c != '\r' && c != '\n')
							continue;

						if (c == '\r' || _at == 0 || text[_at - 1] != '\r')
							_lines++;

						_start = _at + 1;
					}

					return;
				}

				for (var at = _at - 1; at >= position; at--)
					if (text[at] == '\r' || text[at] == '\n' && (at == 0 || text[at - 1] != '\r'))
						_lines--;

				_at    = position;
				_start = position;

				while (_start > 0 && text[_start - 1] != '\n' && text[_start - 1] != '\r')
					_start--;
			}
		}
		""";

	/// <summary>
	/// What a rejected element of a recovering repetition is told about where it stopped: what
	/// would have fit there, said the way <c>Match&lt;T&gt;.Error</c> says it (docs/syntax.md §8.2).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Taken in two steps for the reason <see cref="LocateHelper"/> is two functions. Where the
	/// element is stepped over, only the sets recorded at the place it stopped are kept — the
	/// array the furthest refusal already holds, copied only where several tied there. The words
	/// are made from them as <b>arguments</b> of the factory or the hook, so a hook nobody
	/// implements takes the wording with it when the compiler removes the call.
	/// </para>
	/// <para>
	/// The sets are the parse's furthest refusal, and that is the element's only where the two
	/// are at one place: something further along — a continuation tried at the same boundary
	/// that read on and failed later — has the furthest refusal, and then nothing is said
	/// rather than something about another part of the grammar.
	/// </para>
	/// </remarks>
	internal const string ExpectingHelper = """
		/// <summary>
		/// What would have fit where a rejected element stopped: the sets recorded there since the
		/// turn began, or null where the furthest refusal is elsewhere or nothing was said.
		/// </summary>
		/// <remarks>
		/// <paramref name="stood"/> and <paramref name="tied"/> are where the furthest refusal stood
		/// when the turn began and how many sets tied there then. Where it already stood at that
		/// place — an element before that read across its line and stopped where this one begins —
		/// what was recorded then is that one's: a tie at a place adds to <c>ExpectedMore</c>, and a
		/// set said again in the turn is added again (Refuse_DotGram), so this one's sets are the
		/// ones after the <paramref name="tied"/> that stood there.
		/// </remarks>
		static string[]? Expecting_DotGram(ref Failure failure, int at, int stood, int tied)
		{
			if (failure.Position != at)
				return null;

			var more = failure.ExpectedMore;

			// A count of -1 is nothing said there when the turn began: all of it is the turn's.
			if (stood == at && tied >= 0)
			{
				if (more == null || more.Count <= tied)
					return more != null && Cut_DotGram(more) ? Truncated_DotGram : null;

				return more.Count - tied == 1
					? more[tied]
					: Merged_DotGram(null, more, tied);
			}

			if (more == null || more.Count == 0)
				return failure.Expected;

			return Merged_DotGram(failure.Expected, more, 0);
		}

		// <continued>
		/// <summary>
		/// What would have fit where a streamed element stopped: what the continuation tried first wanted
		/// there, then what the element wanted (§8.2) — the continuation's null where it stopped elsewhere.
		/// </summary>
		static string[]? Continued_DotGram(string[]? first, global::System.Collections.Generic.List<string[]>? more, string[]? element)
		{
			if (first == null && (more == null || more.Count == 0))
				return element;

			var sets = new global::System.Collections.Generic.List<string[]>();

			if (more != null)
				sets.AddRange(more);

			if (element != null)
				sets.Add(element);

			return Merged_DotGram(first, sets, 0);
		}
		// </continued>

		/// <summary>Whether the list still holds the mark of a cut: removals below the cap may leave it with fewer sets than the cap.</summary>
		static bool Cut_DotGram(global::System.Collections.Generic.List<string[]> more)
		{
			for (var at = more.Count - 1; at >= 0; at--)
				if (ReferenceEquals(more[at], Truncated_DotGram))
					return true;

			return false;
		}

		/// <summary>The sets from <paramref name="from"/> on, after the first where there is one, as one.</summary>
		static string[] Merged_DotGram(string[]? first, global::System.Collections.Generic.List<string[]> more, int from)
		{
			var total = first == null ? 0 : first.Length;

			for (var at = from; at < more.Count; at++)
				total += more[at].Length;

			var merged = new string[total];
			var put    = 0;

			if (first != null)
			{
				first.CopyTo(merged, 0);
				put = first.Length;
			}

			for (var at = from; at < more.Count; at++)
			{
				more[at].CopyTo(merged, put);
				put += more[at].Length;
			}

			return merged;
		}

		/// <summary>
		/// The sets as a person reads them — <c>'.' or Digit</c> — each once and in the order they
		/// were recorded; a rule's own <c>on fail</c> words alone where one stands, marked as
		/// <c>Match&lt;T&gt;.Error</c> marks them; or null where there is nothing to say.
		/// </summary>
		static string? Wanted_DotGram(string[]? expected)
		{
			expected = Unguarded_DotGram(expected);

			if (expected == null || expected.Length == 0)
				return null;

			for (var i = 0; i < expected.Length; i++)
				if (expected[i].Length > 0 && expected[i][0] == '\u0000')
					return expected[i];

			var cut = false;

			for (var i = 0; i < expected.Length; i++)
				if (expected[i] == "\u0001")
				{
					cut = true;
					break;
				}

			if (expected.Length == 1 && !cut)
				return expected[0];

			var unique = Distinct_DotGram(expected, out var kept);

			if (kept == 0)
				return "many alternatives, among others";

			var wanted = Listed_DotGram(unique, kept);

			return cut ? wanted + ", among others" : wanted;
		}
		""";

	/// <summary>What was kept of where a rejected element stopped, read where it is built after the parse.</summary>
	internal const string RecalledHelper = """
		/// <summary>The sets kept for the place a rejected element stopped, or null where none were.</summary>
		static string[]? Recalled_DotGram(global::System.Collections.Generic.Dictionary<int, string[]?>? kept, int at)
		{
			return kept != null && kept.TryGetValue(at, out var expected) ? expected : null;
		}
		""";

	/// <summary>
	/// <c>parserExpected</c>: what would have fit, or the rule the element should have been
	/// where nothing more particular was recorded — never null, so that it can be written into a
	/// sentence as it is.
	/// </summary>
	internal const string ExpectedHelper = """
		/// <summary>What would have fit where a rejected element stopped, or the rule it should have been.</summary>
		static string Expected_DotGram(string? wanted, string rule)
		{
			if (wanted == null)
				return rule;

			return wanted[0] == '\u0000' ? wanted.Substring(1) : wanted;
		}
		""";

	/// <summary>
	/// A place in a text that counts lines, as a refusal says it: the C# that spells
	/// <paramref name="line"/> and <paramref name="column"/>, both counted from 1 and each a primary
	/// expression (a name, a call, or parenthesized), which is what a call on it needs.
	/// Every message that names a line and a column says it with this, so that how one is said is
	/// decided here alone.
	/// </summary>
	/// <param name="between">
	/// What the generated code has between the line and the column where it breaks the expression
	/// there: a line ending and the indentation of the line after it; nothing where it does not.
	/// </param>
	internal static string SpokenPlace(string line, string column, string between = " ")
	{
		const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";

		return $"{line}.ToString({Invariant}) +{between}\":\" + {column}.ToString({Invariant})";
	}

	/// <summary>
	/// What a <c>yield</c> throws for an element it could not read: what the parse of the whole
	/// collection says at that place (<see cref="ThrowRefusal"/>), built from what the element's
	/// reading recorded once it has failed, with where it was said before its full stop.
	/// </summary>
	/// <remarks>
	/// The collection is the element repeated and nothing else, so where the element read nothing
	/// the collection could also have ended there, once it holds as many elements as it must: the
	/// end of the input is said beside what the element wanted, as the collection's parse says it.
	/// </remarks>
	/// <param name="file">Where the statements go: the block that throws.</param>
	/// <param name="name">What the author called the publication, which a refusal that names nothing says.</param>
	/// <param name="starved">The C# test of whether more input could still have fit where the reading stopped.</param>
	/// <param name="place">The C# of where it stopped, as the publication's other forms say it.</param>
	/// <param name="ends">
	/// The C# test of whether the collection holds as many elements as it must where the element
	/// began, so that it could have ended there; null where it holds them from the start (<c>Rule*</c>).
	/// </param>
	/// <param name="ties">
	/// What hands the sets that tied over to the match: <c>Handed_DotGram</c>, which gives the list
	/// back to the thread, <c>Tied_DotGram</c> in a trace build, whose sink reads it after; null where
	/// the machine records none.
	/// </param>
	/// <param name="sink">
	/// The trace sink told of the refusal, which is told what a match's <c>Error</c> says, as the
	/// other forms tell it; null where none is told.
	/// </param>
	/// <param name="named">
	/// What the element's rule is said by where it read nothing, as the collection's parse says a call of it
	/// (<c>CSharpEmitter.ElementNamed</c>); null where it is said by what it wanted.
	/// </param>
	/// <param name="said">
	/// Where the reader says refusals by the rule, the C# of what its recorder holds at the furthest place, which is said
	/// in place of the sets of old; null where it records those.
	/// </param>
	internal static void ThrowElementRefusal(
		Writer file, string name, string starved, string place, string? ends, string? ties, string? sink, string? named = null, string? said = null)
	{
		// Where the reader says refusals by the rule, what was expected is what its recorder holds at the furthest place,
		// with nothing tied beside it.
		var expected = said ?? "failure.Expected";

		file.Line($"var starved = {starved};");
		file.Line($"var tied    = {(ties is null || said is not null ? "(string[][]?)null" : ties + "(failure.ExpectedMore)")};");

		if (named is not null)
		{
			file.Line($"var wanted  = failure.Position == start ? {named} : {expected};");
			file.Line();
			file.Line("if (failure.Position == start)");
			file.Then("tied = null;");
		}

		file.Line();

		using (file.Block($"if (failure.Position == start{(ends is null ? "" : " && " + ends)})"))
		{
			file.Line("var ended = new string[tied == null ? 1 : tied.Length + 1][];");
			file.Line();
			file.Line("if (tied != null)");
			file.Then("global::System.Array.Copy(tied, ended, tied.Length);");
			file.Line();
			file.Line("ended[ended.Length - 1] = new[] { \"end of input\" };");
			file.Line("tied = ended;");
		}

		file.Line();
		file.Line(
			$"var error = {MatchType}<object?>.Failed(starved ? {OutcomeType}.Incomplete : {OutcomeType}.NoMatch, " +
			$"starved ? \"Expected more input.\" : \"Input does not match '{name}'.\", failure.Position, {(named is null ? expected : "wanted")}, tied).Error!;");
		file.Line();

		if (sink is not null)
		{
			file.Line($"if ({sink} != null && {sink}.HearsRejections)");
			file.Then($"{sink}.Rejected(failure.Position, error);");
			file.Line();
		}

		file.Line("throw new global::System.FormatException(");
		file.Then("(error.EndsWith(\".\", global::System.StringComparison.Ordinal) ? error.Substring(0, error.Length - 1) : error) +");
		file.Then($"\" at \" + {place} + \".\");");
	}

	/// <summary>
	/// <c>parserMessage</c> and the hook's <c>message</c>: what would have fit and where, the
	/// place said as a line and a column because a person is who reads it.
	/// </summary>
	/// <remarks>
	/// A rule's <c>on fail</c> is a sentence of the author's, and it is given the place the same
	/// way: its closing full stop moves to after it.
	/// </remarks>
	internal const string RejectedHelper = """
		/// <summary>Why an element was rejected, and where reading it stopped, <c>line:column</c>.</summary>
		static string Rejected_DotGram(string? wanted, string rule, string place)
		{
			var at = " at " + place + ".";

			if (wanted == null)
				return "Input does not match '" + rule + "'" + at;

			if (wanted[0] != '\u0000')
				return "Expected " + wanted + at;

			var said = wanted.Substring(1);

			return (said.EndsWith(".", global::System.StringComparison.Ordinal) ? said.Substring(0, said.Length - 1) : said) + at;
		}
		""";
}

static partial class CSharpEmitter
{
	/// <summary>
	/// What a direct rendering needs beside the methods it writes: the tape of ways back,
	/// the refusal recorder, and the walk that says how far a literal run matched.
	/// </summary>
	/// <remarks>
	/// One copy per file, untagged: every direct rendering in the file shares it, and a
	/// machine rendered the other way never names it. The tape is rented per parse and
	/// kept per thread, the way the engine keeps its parser.
	/// </remarks>
	/// <summary>
	/// One of the support's optional halves, kept or dropped whole: everything between a
	/// <c>// &lt;tag&gt;</c> line and its <c>// &lt;/tag&gt;</c>, the two sentinels included.
	/// </summary>
	/// <remarks>
	/// The support is one text and nearly all of it is wanted by every grammar, so what a grammar
	/// does not want is written in place and taken out here rather than spliced in from constants
	/// of its own: the text stays one readable piece. The marks journal is four kilobytes of a
	/// generated file, not a line of it reachable by a grammar that declares no <c>state</c>.
	/// </remarks>
	static string Region(string text, string tag, bool keep)
	{
		var opened = "// <" + tag + ">";
		var closed = "// </" + tag + ">";

		while (true)
		{
			var from = text.IndexOf(opened, StringComparison.Ordinal);

			if (from < 0)
				return text;

			var to = text.IndexOf(closed, from, StringComparison.Ordinal);

			// The constant is ours, so an unclosed region is a mistake in it and not an input.
			if (to < 0)
				throw new InvalidOperationException($"the support's <{tag}> region is not closed.");

			// Whole lines, so neither sentinel leaves its indentation or its newline behind.
			var head = text.LastIndexOf('\n', from) + 1;
			var body = text.IndexOf('\n', from) + 1;
			var foot = text.LastIndexOf('\n', to) + 1;
			var tail = text.IndexOf('\n', to);

			// A region that ends the text leaves no newline after it, and `tail` at 0 would put the
			// whole text back and never finish.
			tail = tail < 0 ? text.Length : tail + 1;

			text = keep
				? text.Substring(0, head) + text.Substring(body, foot - body) + text.Substring(tail)
				: text.Substring(0, head) + text.Substring(tail);
		}
	}

	internal const string DirectSupport = """
		/// <summary>The ways back still open in a direct parse (Machine.Direct.cs).</summary>
		/// <remarks>
		/// Two integers per way: the alternative in force, and the last one there is. A
		/// way whose first is not below its second is spent — it stays on the tape so that a
		/// replay reads the same decisions in the same places, and is never taken again.
		/// The second of a spent way may instead say, below zero, where a stretch of spent ways that
		/// ends at it begins (<see cref="Retry"/>).
		/// </remarks>
		sealed class Ways_DotGram
		{
			internal int[] Items = new int[32];

			/// <summary>How many ways are on the tape.</summary>
			internal int Count;

			/// <summary>The next way a replay reads; equal to <see cref="Count"/> when nothing is being replayed.</summary>
			internal int Cursor;

			/// <summary>
			/// What was recognized, for building values with once the parse has accepted: one
			/// record per completed valued rule, written after its children, each starting
			/// with its own length so that a walk from the front steps from record to record.
			/// </summary>
			internal int[] Log = new int[64];

			/// <summary>How much of the log is written.</summary>
			internal int LogCount;

			/// <summary>How many records the log holds: the number the next one is given.</summary>
			/// <remarks>
			/// A record is named by its number and not by where it was written, so that the
			/// tables the walk builds into are as long as there are records and not as long as
			/// the log. On a real grammar that is four or five times shorter, which is the
			/// difference between a table that fits in the first cache and one that does not.
			/// </remarks>
			internal int Records;

			/// <summary>Which record finished most recently: the number a caller captures.</summary>
			internal int Last = -1;

			/// <summary>
			/// How much of the log the values built for a guard still stand for: a record
			/// below this that was built need not be built again, and one above it was
			/// written since — the log was put back past it and has grown again.
			/// </summary>
			internal int Built;
			// <snap>

			/// <summary>Where the log stood: what a reading given back puts it back to.</summary>
			/// <remarks>
			/// Passed by value and not by reference, so that it stays three registers in the method
			/// that took it rather than a struct in memory whose address escaped.
			/// </remarks>
			internal struct Snapshot
			{
				internal int LogCount;
				internal int Records;

				/// <summary>
				/// The last record closed: a reference to a record is <see cref="Last"/> at the moment it is
				/// pushed, so one left pointing into an abandoned reading names a record the parse no longer has.
				/// </summary>
				internal int Last;
			}

			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal Snapshot Snap()
			{
				Snapshot mark;

				mark.LogCount = LogCount;
				mark.Records  = Records;
				mark.Last     = Last;

				return mark;
			}
			// <rewind>

			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void Rewind(Snapshot mark)
			{
				LogCount = mark.LogCount;
				Records  = mark.Records;
				Last     = mark.Last;
			}
			// </rewind>
			// <rewindbuilt>

			/// <summary>
			/// The log put back, and the watermark of what a guard built with it: a record above
			/// it is one written since, and a value built in a derivation that was then abandoned is
			/// not the value of the record the next derivation writes at the same place. A method of its
			/// own rather than a flag, so that the give-back where nothing builds has no branch.
			/// </summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void RewindBuilt(Snapshot mark)
			{
				LogCount = mark.LogCount;
				Records  = mark.Records;
				Last     = mark.Last;

				if (Built > mark.Records)
					Built = mark.Records;
			}
			// </rewindbuilt>
			// </snap>

			// <expectations>
			/// <summary>
			/// What each element a recovering repetition stepped over wanted where it stopped, by that
			/// place: read when the element is built, which is after the parse.
			/// </summary>
			internal global::System.Collections.Generic.Dictionary<int, string[]?>? Expectations;
			// </expectations>

			// <marks>
			/// <summary>The marks open right now: each one's log position, innermost last.</summary>
			/// <remarks>
			/// <b>Kept as the reader goes, because it used to be recomputed from the log's start on every
			/// materialise.</b> The walk needs the marks standing over where it begins; the pass that found
			/// them replayed every push and pop from position zero, so a text of n bracketing constructs
			/// cost 1 + 2 + ... + n. Counted on a lambda of n sibling blocks: 512 steps A BLOCK at 25
			/// blocks and 8,387 at 400, four times a doubling — 3,354,800 steps in all for a text whose
			/// walks list forty records a block at every size.
			/// </remarks>
			internal int[] MarkOpen = new int[8];

			/// <summary>How many of them there are.</summary>
			internal int MarkDepth;

			/// <summary>
			/// Every change to that stack, in log order, so a give-back can undo exactly the ones it
			/// discards: the mark's log position, whether it opened or closed, for an open the slot
			/// value it overwrote, the entry of the mark innermost before it (<see cref="MarkInner"/>),
			/// and for an open how many marks stood under it.
			/// </summary>
			/// <remarks>
			/// <b>A bare stack is not exact here, and the case is reachable.</b> A mark brackets one node —
			/// open, the node, close — and a give-back puts the log back to a way's mark. Where the way was
			/// opened OUTSIDE the marked node, an alternative given up after the open was written and before
			/// the close discards the open alone: the mark is gone from the log and nothing ever closed it,
			/// so a stack that pushed on open and popped on close stands one too deep for the rest of the
			/// parse, pointing at a log slot the next alternative has since rewritten. The replayed pass was
			/// right about this for free, since it read a log that no longer held the open.
			/// <para>
			/// <b>Reached, and consulted by nothing — both measured.</b> An alternative abandoned INSIDE a
			/// marked node discards its open with nothing having closed it, since the close is written only
			/// once the node is read: an instrumented unwind that throws on an unbalanced discard fires at
			/// net=-1 in <c>MarkGiveBackTests</c>' <c>Both</c> and <c>NoGuard</c>, and not in its
			/// <c>AfterTheClose</c>, whose failure lands outside the mark. But no walk any suite makes reads
			/// the stack in that state — a bare stack passes all five suites — because every such walk begins
			/// at log position zero, where the marks are read off the log in front of it. That is a property
			/// of today's grammars, not of the reader: a grammar that materialises from a mid-log position
			/// after such a give-back would get a silent wrong answer. So the journal stays, and
			/// <c>MarkJournalTests</c> witnesses it directly rather than through a grammar — three
			/// implementations, the kept stack against the replayed pass against a bare one.
			/// </para>
			/// <para>
			/// Closes are journalled for the same reason and not because a truncation that discards one
			/// while keeping its open is known to happen: what makes this exact is that every entry is
			/// undone, not an argument about which entries a give-back can reach.
			/// </para>
			/// <para>
			/// <b>Why the journal is exact</b>, which is the watermark's argument: the log changes in
			/// exactly two ways, appending and truncation to a mark. So these entries are made in log
			/// order and undone in exactly reverse log order, each once — amortised O(1) apiece.
			/// </para>
			/// <para>
			/// The overwritten slot is needed for one case and no other: A opens at slot 0 and closes, B
			/// reuses slot 0, and a give-back lands between A's open and its close. Undoing B has to put
			/// A's position back before undoing A's close raises the depth over it.
			/// </para>
			/// <para>
			/// The fourth integer makes the opens a tree: for an open, the open it was placed inside; for
			/// a close, the open it closes. So the marks standing over any place in the log, and not only
			/// over its end, are the chain up from one entry (<see cref="MarkStanding"/>): what a walk
			/// that builds only the records a guard reaches reads, without stepping over the rest. The
			/// fifth says how deep in that chain the open is.
			/// </para>
			/// </remarks>
			internal int[] MarkLog = new int[40];

			/// <summary>How much of that journal is written; five integers an entry.</summary>
			internal int MarkLogCount;

			/// <summary>The entry in <see cref="MarkLog"/> of the innermost mark open right now; -1 for none.</summary>
			internal int MarkInner = -1;

			/// <summary>
			/// The entries whose marks the store's stack of marks holds, one a depth, as a walk that follows
			/// references last put them there; <see cref="MarkKept"/> of them stand.
			/// </summary>
			/// <remarks>
			/// So that the next record that asks for the marks rewrites only the depths where its chain
			/// differs: on a nest with a mark at every level, the chain of each level's record is the one
			/// before it with a mark more, and rewriting it whole was the depth of the nest at every level.
			/// </remarks>
			internal int[] MarkEntries = new int[8];

			/// <summary>How many of <see cref="MarkEntries"/> the store's stack still holds.</summary>
			internal int MarkKept;

			/// <summary>
			/// How far down the journal has been put back since <see cref="MarkEntries"/> were written: an
			/// entry at or above this may be another mark's now.
			/// </summary>
			internal int MarkLowest;

			// </marks>
			// <memo>
			/// <summary>
			/// Where each rule a reader remembers has failed in the reading under way: a bit a rule and a
			/// word a token, counted from where the reading began (Machine.Memo.cs).
			/// </summary>
			/// <remarks>
			/// Here rather than in the reader because a reading carried onto another stack takes the tape
			/// with it, and the memo has to go too; and because the tape is pooled, so a reading of the
			/// size of the last allocates nothing. Its room counts in <see cref="Return"/>'s bound with the
			/// rest, two integers a word.
			/// </remarks>
			internal ulong[] Memo = new ulong[0];

			/// <summary>The token the first word stands for.</summary>
			internal int MemoAt;

			/// <summary>How many words from the start have been written since the memo was last cleared.</summary>
			internal int MemoUsed;

			/// <summary>Begins a reading at <paramref name="at"/> that may need <paramref name="words"/> words: nothing failed yet.</summary>
			/// <remarks>
			/// Cleared over what the last reading wrote and no further, so that a short reading of a long
			/// input clears what it used and not the whole of its room.
			/// </remarks>
			internal void Memoise(int at, int words)
			{
				if (MemoUsed > 0)
				{
					global::System.Array.Clear(Memo, 0, MemoUsed);
					MemoUsed = 0;
				}

				if (Memo.Length < words)
					Memo = new ulong[global::System.Math.Max(words, Memo.Length * 2)];

				MemoAt = at;
			}
			// </memo>
			// <kept>
			/// <summary>
			/// Where each rule a reader remembers the successes of ended, and what it left: two integers a
			/// token — the end, the index of the value kept — in a run a rule, counted from where the
			/// reading began; whether a cell is written is a bit of <see cref="Memo"/>, cleared with the
			/// failures' (Machine.Memo.cs).
			/// </summary>
			/// <remarks>
			/// A run a rule rather than a row a token, so that a rule read at one token after another
			/// writes and reads neighbouring cells. The values kept are let go when the tape is returned:
			/// nothing a reading kept outlives it, and the parse holds what it built through its result alone.
			/// </remarks>
			internal int[] Kept = new int[0];

			/// <summary>How long one rule's run is in the reading under way: two integers a token.</summary>
			internal int KeptRun;

			/// <summary>How many cells the reading under way can use, for the bound a pooled tape is held under.</summary>
			internal int KeptUsed;

			/// <summary>The values the cells name, in the order they were kept.</summary>
			internal object?[] KeptValues = new object?[16];

			/// <summary>How many of them there are.</summary>
			internal int KeptCount;

			/// <summary>How many the last reading kept, for the bound a pooled tape is held under: the count is cleared when it is returned.</summary>
			internal int KeptPeak;

			/// <summary>A reading begun: room for a run a rule over its tokens.</summary>
			internal void KeepRoom(int rules, int tokens)
			{
				KeptRun  = tokens * 2;
				KeptUsed = rules * KeptRun;

				if (Kept.Length < KeptUsed)
					Kept = new int[global::System.Math.Max(KeptUsed, Kept.Length * 2)];
			}

			/// <summary>A value a remembered rule left, kept for a second entry there: its index.</summary>
			internal int Keep(object value)
			{
				if (KeptCount == KeptValues.Length)
					global::System.Array.Resize(ref KeptValues, KeptCount * 2);

				KeptValues[KeptCount] = value;

				return KeptCount++;
			}
			// </kept>
			// <units>
			/*UNITS*/
			// </units>

			#if DOTGRAM_CHECKS

			/// <summary>
			/// How many records the parse has, for the walk to check a reference against as it follows it.
			/// <b>Compiled only under <c>DOTGRAM_CHECKS</c>, which no project defines; not a supported
			/// setting.</b>
			/// </summary>
			/// <remarks>
			/// A reference must name a record this parse has. Checking it against the LENGTH of the liveness
			/// array instead would be checking the symptom: that array only grows, so a thread whose earlier
			/// parse was larger absorbs a bad reference and marks an unrelated record as reached, and a
			/// thread whose array is still short throws. Thread-static for the same reason the stores are.
			/// </remarks>
			[global::System.ThreadStatic]
			// Initialised for the same reason the counters are: a grammar with no walk never assigns it,
			// and CS0649 is an error where a consumer treats warnings as errors. With [ThreadStatic] the
			// initialiser runs for the first thread only, which for a zero default is what every other
			// thread gets anyway.
			internal static int CheckRecords = 0;

			#endif

			#if DOTGRAM_COUNTS

			/// <summary>
			/// What the materialising walk did, for a test that gates it by counting rather than by a
			/// clock (<c>ReaderCountTests</c>, which says why). <b>Compiled only under
			/// <c>DOTGRAM_COUNTS</c>, which no project defines; it is not a supported setting.</b>
			/// </summary>
			// Initialised, not merely declared: a grammar whose walk never reaches one of these — no
			// marks, or nothing that materialises at all — leaves it unassigned, and CS0649 is an ERROR
			// where a consumer treats warnings as errors (DotGram.Compatibility does, on purpose).
			internal static long CountWalks = 0;

			/// <summary>Records the scan listed, summed over every walk.</summary>
			internal static long CountListed = 0;

			/// <summary>Standing marks the walk read, summed over every walk.</summary>
			internal static long CountMarkSteps = 0;

			/// <summary>
			/// Ways the retries looked at, summed over every retry, for a test that holds them to the input
			/// rather than to its square.
			/// </summary>
			internal static long RetrySteps = 0;

			#endif
			/// <summary>
			/// Captures collected while a rule runs and gathered into its record at the end:
			/// three integers each — the slot, and either a record and -1, or a start and end.
			/// </summary>
			internal int[] Refs = new int[48];

			/// <summary>How much of the side stack is in use.</summary>
			internal int RefsCount;

			/// <summary>Where the record being written begins: where its length is written when it closes.</summary>
			internal int Opened;
			int _number;

			[global::System.ThreadStatic]
			static Ways_DotGram? _spare;

			/// <summary>Spares below the one slot, for parses reached from inside others; made the first time one is.</summary>
			[global::System.ThreadStatic]
			static Ways_DotGram?[]? _deeper;

			[global::System.ThreadStatic]
			static int _deeperCount;

			/// <summary>A tape too large for the ordinary slot, kept while the work still wants it.</summary>
			[global::System.ThreadStatic]
			static Ways_DotGram? _large;

			/// <summary>Parses in a row that did not use the room, each by its part of a round (a round counts 2^24); at <c>LargeIdle</c> rounds it is let go of.</summary>
			[global::System.ThreadStatic]
			static long _largeIdle;

			/// <summary>And where it goes then: reachable while nothing else wants the memory.</summary>
			[global::System.ThreadStatic]
			static global::System.WeakReference<Ways_DotGram>? _largeLetGo;

			/// <summary>Parses in a row that left most of the ordinary spare's room unused, counted the same way.</summary>
			[global::System.ThreadStatic]
			static long _spareIdle;

			/// <summary>And where the ordinary spare goes when it has been too big for too long.</summary>
			[global::System.ThreadStatic]
			static global::System.WeakReference<Ways_DotGram>? _spareLetGo;

			/// <summary>
			/// Eight is a claim, not a taste: if eight parses in a row have not wanted the large
			/// tape, this thread's work has changed and the next parse is unlikely to want it
			/// either. Holding it through a few small parses costs the memory we were holding a
			/// moment ago anyway; holding it through a hundred would be hoarding.
			///
			/// Counted against the entry whose parse last used the room: a parse of that entry counts
			/// a whole round, and a parse of another entry - a part of a text read from a position
			/// after the whole of it - counts only its use against an eighth of the room, and at least
			/// one value's worth, so such parses let the tape go once together they have used as much
			/// room as it holds. Each counts at least 1/512 of a round, so no more than 4,096 of them,
			/// however small, hold a tape however large (CSharpEmitter.Aged).
			/// </summary>
			const int LargeIdle = 8;

			/// <summary>The same count for the ordinary slot, read the same way.</summary>
			const int SpareIdle = 8;

			/// <summary>The entry the parse holding this tape was rented by (Machine.EntryNumber).</summary>
			internal int Renter;

			/// <summary>The entry whose parse last used the room, or that made the tape: its parses age it by whole rounds.</summary>
			internal int Owner;

			internal static Ways_DotGram Rent(int entry)
			{
				var spare = _spare;

				if (spare != null)
					_spare = null;
				else if (_deeperCount > 0)
				{
					spare = _deeper![--_deeperCount]!;
					_deeper![_deeperCount] = null;
				}
				else if (_large != null)
				{
					spare = _large;
					_large = null;
				}
				else if (_largeLetGo != null && _largeLetGo.TryGetTarget(out var letGo))
				{
					spare = letGo;
					_largeLetGo.SetTarget(null!);
				}
				else if (_spareLetGo != null && _spareLetGo.TryGetTarget(out var letGoSpare))
				{
					spare = letGoSpare;
					_spareLetGo.SetTarget(null!);
				}
				else
					return new Ways_DotGram { Renter = entry, Owner = entry };
				spare.Renter = entry;
				spare.Count = 0;
				spare.Cursor = 0;
				spare.LogCount  = 0;
				spare.Records   = 0;
				spare.RefsCount = 0;
				spare.Last      = -1;
				spare.Built     = 0;
				// <turnsteps>
				spare.Noted       = 1;
				spare.Free        = 0;
				spare.Uncollected = 0;
				// </turnsteps>
				// <expectations>
				spare.Expectations?.Clear();
				// </expectations>
				// <marks>
				spare.MarkDepth    = 0;
				spare.MarkLogCount = 0;
				spare.MarkInner    = -1;
				spare.MarkKept     = 0;
				spare.MarkLowest   = 0;
				// </marks>

				return spare;
			}

			internal static void Return(Ways_DotGram ways)
			{
				// <kept>
				// Nothing a reading kept outlives it: the values a second entry was handed are the
				// result's to hold, or nobody's.
				ways.KeptPeak = ways.KeptCount;

				if (ways.KeptCount > 0)
				{
					global::System.Array.Clear(ways.KeptValues, 0, ways.KeptCount);
					ways.KeptCount = 0;
				}

				// </kept>
				// <expectations>
				// What a parse that rejected many elements kept for them is let go rather than
				// pooled: a dictionary cleared keeps its room, and the room is the parse's, not the
				// next one's.
				if (ways.Expectations != null && ways.Expectations.Count > 64)
					ways.Expectations = null;

				// </expectations>
				// The room the tape holds and what this parse used of it, in one unit: every array
				// here is indexed by the same thing, so the bound's capacities and the release's
				// counts are the same quantity twice.
				var room = (long)ways.Items.Length + ways.Log.Length + ways.Refs.Length/*MEMOROOM*//*PLACESROOM*//*SKIPROOM*/;
				var used = ways.Count * /*WAYWIDTH*/2L + ways.LogCount + ways.RefsCount/*MEMOUSED*/;

				// Bound retained capacity, including an earlier parse's high-water size. Past it
				// the tape is not thrown away — that was a cliff rather than a bound: one entry
				// over and the next parse of a document that size grew everything again from
				// nothing, which cost twenty times the memory of a document a third smaller.
				// It goes to a slot of its own instead, held while the work keeps wanting it
				// (Return, LargeIdle) and let go of by the collector afterwards. Handing it to
				// ArrayPool<T>.Shared instead was considered and is not the same thing: that
				// pool's largest kept array is 2^20 elements, the very number this bound is
				// written in, so it would decline exactly these arrays and "pool it" would mean
				// "drop it" in more words.
				if (room > 1048576)
				{
					if (_large != null && !ReferenceEquals(_large, ways))
						(_largeLetGo ??= new global::System.WeakReference<Ways_DotGram>(_large)).SetTarget(_large);

					// The same question the ordinary slot asks below: is the room far larger than the
					// use. The bound decides which slot holds the tape, not whether to keep it.
					if (room <= 4L * used)
					{
						_largeIdle = 0;
						ways.Owner = ways.Renter;
					}
					else if ((_largeIdle += ways.Renter == ways.Owner ? 1L << 24 : global::System.Math.Max((global::System.Math.Min(room, LargeIdle * (used + 1L)) << 24) / room, 1L << 15) + 1L) >= LargeIdle << 24)
					{
						(_largeLetGo ??= new global::System.WeakReference<Ways_DotGram>(ways)).SetTarget(ways);
						_large = null;
						_largeIdle = 0;

						return;
					}

					_large = ways;

					return;
				}

				// The ordinary slot lets go by the rule the parked one uses, counted where a parse
				// ENDS, against what it used and by which entry. Four times and not twice because a
				// table grows to at least double: one doubling is the slack a steady workload leaves,
				// and two is a workload that has shrunk.
				if (room <= 4L * used)
				{
					_spareIdle = 0;
					ways.Owner = ways.Renter;
				}
				else if ((_spareIdle += ways.Renter == ways.Owner ? 1L << 24 : global::System.Math.Max((global::System.Math.Min(room, SpareIdle * (used + 1L)) << 24) / room, 1L << 15) + 1L) >= SpareIdle << 24)
				{
					(_spareLetGo ??= new global::System.WeakReference<Ways_DotGram>(ways)).SetTarget(ways);
					_spareIdle = 0;

					return;
				}

				if (_spare == null)
					_spare = ways;
				else if (_deeperCount < /*DEEPER*/)
					(_deeper ??= new Ways_DotGram?[/*DEEPER*/])[_deeperCount++] = ways;
			}

			/// <summary>Opens a way at the end of the tape, in force at its first alternative.</summary>
			internal int Open(int last) => Open(0, last);

			/// <summary>Opens a way at the end of the tape, in force at <paramref name="at"/>.</summary>
			internal int Open(int at, int last)
			{
				// <growinline>
				if (Count * 2 + 2 > Items.Length)
					global::System.Array.Resize(ref Items, Items.Length * 2);
				// </growinline>
				// <growcall>
				if (Count * 2 + 2 > Items.Length)
					Grow();
				// </growcall>

				Items[Count * 2]     = at;
				Items[Count * 2 + 1] = last;
				// <sealskip>
				Skip[Count] = 0;
				// </sealskip>
				Count++;
				Cursor = Count;

				return Count - 1;
			}

			/// <summary>
			/// Takes the latest way decided since <paramref name="segment"/> that still has an
			/// alternative left, drops everything decided after it, and sets the replay to
			/// begin at the segment. False when none is left, and then nothing moves.
			/// </summary>
			/// <remarks>
			/// <para>
			/// Only what stands before the cursor is the construct's own. During a replay the
			/// tape past the cursor is the future — decisions of what comes after, waiting to
			/// be read again — and a construct that fails on the way there, exactly as it did
			/// the first time, must leave that future alone.
			/// </para>
			/// <para>
			/// A retry that finds none leaves the ways it looked at where they are, spent: a replay reads
			/// them again. The constructs around it ask in their turn, each from the same cursor, and each
			/// walked every one of those ways once more — a refusal that came back through d levels of a
			/// rule that opens a way cost the square of d in ways looked at: 128 million at 8,000 levels
			/// of <c>A = 'x' &amp; 'y' | 'x' &amp; A &amp; 'z'</c>, against 16 thousand entries of the rule. So
			/// the retry that found none says so in the tape: the last way it looked at holds, where a
			/// spent way's reach was, where the stretch it found spent begins, below zero so that it reads
			/// as spent wherever it is asked, and the retries around it step over the stretch in one move.
			/// A spent way is touched by nothing but a cut of the tape at or below it and
			/// <see cref="Open(int, int)"/>, which writes a reach of its own; a seal steps over the stretch
			/// as a retry does. So the pointer stays true for as long as it can be read.
			/// </para>
			/// </remarks>
			internal bool Retry(int segment)
			{
				var way = Cursor - 1;

				while (way >= segment)
				{
					#if DOTGRAM_COUNTS
					RetrySteps++;
					#endif

					var last = Items[way * 2 + 1];

					// A stretch a retry found spent ends here, and is stepped over whole. Asked before the
					// seals' pointer, which never reaches further: a retry that walks on past a sealed
					// stretch writes the further reach, and a seal that ends at a retry's pointer moves it on.
					if (last < 0)
					{
						way = -last - 2;

						continue;
					}

					// <sealskip>
					// A sealed stretch ends here: every way in it is spent, so it is stepped over whole.
					if (Skip[way] > 0)
					{
						way = Skip[way] - 2;

						continue;
					}

					// </sealskip>
					if (Items[way * 2] < last)
					{
						Items[way * 2]++;
						Count  = way + 1;
						Cursor = segment;

						return true;
					}

					way--;
				}

				// Every way past this one up to the cursor is spent. One way alone needs no pointer.
				if (way + 2 < Cursor)
					Items[Cursor * 2 - 1] = -way - 2;

				return false;
			}

			/// <summary>
			/// Moves a way on to its next alternative once the one in force is spent, and
			/// drops what that alternative decided: the next one starts from nothing.
			/// </summary>
			internal void Next(int way, int value)
			{
				Items[way * 2] = value;
				Count  = way + 1;
				Cursor = way + 1;
			}

			/// <summary>
			/// <see cref="Next(int, int)"/>, and the way now reaches <paramref name="last"/>:
			/// as far as the alternative it moved to could be mended from.
			/// </summary>
			internal void Next(int way, int value, int last)
			{
				Items[way * 2]     = value;
				Items[way * 2 + 1] = last;
				Count  = way + 1;
				Cursor = way + 1;
			}

			/// <summary>Spends every way decided since the segment, keeping its decision.</summary>
			// <nosealskip>
			internal void Seal(int segment)
			{
				for (var way = segment; way < Cursor; way++)
					Items[way * 2 + 1] = Items[way * 2];
			}
			// </nosealskip>
			// <sealskip>
			/// <remarks>
			/// Walked from the end down, stepping over each stretch an earlier seal inside this one
			/// already spent, and leaving a pointer at its own last way for the seals and the retries
			/// around it to step over it in one move. Without it a seal walked again every way the
			/// seals nested inside it had spent, and a sealed group in a recursion read d deep cost
			/// the square of d: 4.5 seconds at 131,072 levels of a two-rule control grammar, against
			/// 3.6 milliseconds with the pointers.
			/// </remarks>
			internal void Seal(int segment)
			{
				var way = Cursor - 1;

				while (way >= segment)
				{
					#if DOTGRAM_COUNTS
					CountSealSteps++;
					#endif

					// What a retry found spent (Retry) is spent already, and keeps its pointer, which is
					// asked first, as a retry asks it, and is moved on below where this seal reaches further.
					if (Items[way * 2 + 1] < 0)
					{
						way = -Items[way * 2 + 1] - 2;

						continue;
					}

					var from = Skip[way];

					if (from > 0)
					{
						way = from - 2;

						continue;
					}

					Items[way * 2 + 1] = Items[way * 2];
					way--;
				}

				if (Cursor > segment)
				{
					Skip[Cursor - 1] = segment + 1;

					// A retry's pointer at this way that stops short of where this seal began is moved on
					// to there: it is the one asked first, so it reaches at least as far as the seal's.
					if (Items[Cursor * 2 - 1] < -segment - 1)
						Items[Cursor * 2 - 1] = -segment - 1;
				}
			}

			/// <summary>
			/// Beside each way, where the sealed stretch that ends at it begins, plus one; zero where no
			/// seal ends there. Every way in such a stretch is spent, and no retry and no move to a next
			/// alternative touches a spent way, so a pointer stays true until the tape is cut back below
			/// it. It is cleared where a way is opened at its place again rather than where the tape is
			/// cut: the cut is in the moves that are written at every turn of a repetition, and anything
			/// more there stopped the JIT inlining them into the readers that make them.
			/// </summary>
			internal int[] Skip = new int[16];

			#if DOTGRAM_COUNTS

			/// <summary>
			/// Ways the seals looked at, summed over every seal, for a test that holds them to the input
			/// rather than to its square. <b>Compiled only under <c>DOTGRAM_COUNTS</c>.</b>
			/// </summary>
			internal static long CountSealSteps = 0;

			#endif

			/// <summary>
			/// More room for the ways and the pointers beside them, together: out of line, so that
			/// <see cref="Open(int, int)"/> stays small enough to be inlined where it is called.
			/// </summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
			void Grow()
			{
				global::System.Array.Resize(ref Items, Items.Length * 2);
				global::System.Array.Resize(ref Skip, Items.Length / 2);
				// <turnsteps>
				global::System.Array.Resize(ref Stamps, Items.Length / 2 + 1);
				// </turnsteps>
			}

			// </sealskip>
			// <places>

			/// <summary>
			/// Where each way's reading stood, two integers a way beside <see cref="Items"/>: for a run,
			/// where it ended; for a turn, where it began, and for the first turn of a repetition the
			/// last way the repetition took — or, where a replay writes the turns down
			/// (<see cref="Chain"/>), the last turn written down, and beside every such turn's place the
			/// turn written down before it.
			/// </summary>
			/// <remarks>
			/// <para>
			/// A replay reads the same decisions in the same places, and without these it reached each
			/// one again by reading again what led to it: a run scanned to its end and then cut back,
			/// every turn of a repetition called again. That made a way cost as much as the text in front
			/// of it, and a refusal after k repetitions that can take the same characters grew a power of
			/// n above what the engine, which resumes a way where it was opened, takes for the same ways.
			/// With these a replay steps over a run or a repetition's turns in one move.
			/// </para>
			/// <para>
			/// Beside the tape and not in it, because the second integer of a way is how far it reaches,
			/// and <see cref="Seal"/> writes over it. Only a way whose place was written is asked for it:
			/// one opened with its place, or one a replay wrote down.
			/// </para>
			/// </remarks>
			internal int[] Places = new int[32];

			/// <summary>
			/// Opens a way at the end of the tape, in force at <paramref name="at"/>, and writes where its
			/// reading stood: where a run ended, or where a turn begins.
			/// </summary>
			internal int Open(int at, int last, int place)
			{
				var way = Open(at, last);

				if (Places.Length < Items.Length)
					global::System.Array.Resize(ref Places, Items.Length);

				Places[way * 2] = place;

				return way;
			}
			// <placechain>

			/// <summary>
			/// Begins writing down the turns of the repetition whose first turn opened <paramref name="way"/>:
			/// marks the way as one that keeps them, and empties the chain that begins beside it.
			/// </summary>
			/// <remarks>
			/// <para>
			/// The mark is in the way itself: two more in the alternative it is in force at, and two more in
			/// how far it reaches where it could still be moved, so that a retry moves it as it would have
			/// and a way that was spent stays spent. Its reader takes the alternative from the lowest bit.
			/// A way opened again in the same place is written whole (<see cref="Open(int, int)"/>), and so
			/// says by itself that nothing is written down beside it, which a note beside the way could
			/// not: the tape is cut where an alternative fails (<see cref="Next(int, int)"/>) with nothing
			/// said to anyone. So the first reading of a repetition writes nothing down, and a turn that is
			/// read once costs what it would without any of this.
			/// </para>
			/// <para>
			/// Beside the first turn's way stands the last turn written down, and beside each of those the
			/// one before it, back to the first turn's way itself. A replay that reads the first turn's way
			/// walks back from the last to the first of them that is still on the tape, and takes the chain
			/// up from there: what it passed, a retry cut. Only a replay writes a turn down, as it reads it
			/// again, so every way in the chain was on the tape when the first turn's way was last read,
			/// and whatever is cut and opened again above one of them is cut by something that stands
			/// after it in this very reading of the repetition, or by a retry that begins before the
			/// repetition and so reads the first turn's way again before anything is opened.
			/// </para>
			/// </remarks>
			internal void Chain(int way)
			{
				if (Places.Length < Items.Length)
					global::System.Array.Resize(ref Places, Items.Length);

				if (Items[way * 2] < 2)
				{
					if (Items[way * 2] < Items[way * 2 + 1])
						Items[way * 2 + 1] += 2;

					Items[way * 2] += 2;
				}

				Places[way * 2 + 1] = way;
			}

			/// <summary>
			/// Writes down a turn a replay reads again, after the turn written down before it in the chain
			/// that begins at <paramref name="first"/>: where it begins, for the replay that steps to it.
			/// </summary>
			internal void Place(int first, int way, int place)
			{
				if (Places.Length < Items.Length)
					global::System.Array.Resize(ref Places, Items.Length);

				Places[way * 2]       = place;
				Places[way * 2 + 1]   = Places[first * 2 + 1];
				Places[first * 2 + 1] = way;
			}

			/// <summary>
			/// Takes back that the turns of the repetition whose first turn opened <paramref name="way"/>
			/// are written down (<see cref="Chain"/>): the reading that calls every one of them again
			/// writes none down, and the next that finds the way begins the chain anew.
			/// </summary>
			/// <remarks>
			/// The way is left as it would stand had nothing been written down: in force where it was, and
			/// reaching past that only where it could still be moved. A way a seal spent while it was
			/// marked reaches no further than where it is in force, and stays spent.
			/// </remarks>
			internal void Unchain(int way)
			{
				var at = Items[way * 2];

				if (at < 2)
					return;

				Items[way * 2 + 1] = at < Items[way * 2 + 1] ? 1 : at - 2;
				Items[way * 2]     = at - 2;
			}
			// <ceilings>

			/// <summary>
			/// Beside the way of each turn a replay wrote down, the ceiling the turn began under, where a
			/// turn may move it: a replay that steps to the turn takes the ceiling up from here, as the
			/// turns it stepped over left it.
			/// </summary>
			internal int[] Ceilings = new int[16];

			/// <summary>Writes down the ceiling the turn of <paramref name="way"/> began under.</summary>
			internal void Ceil(int way, int ceiling)
			{
				if (Ceilings.Length < Items.Length / 2)
					global::System.Array.Resize(ref Ceilings, Items.Length / 2);

				Ceilings[way] = ceiling;
			}
			// </ceilings>
			// </placechain>
			// </places>
			// <turnsteps>

			/// <summary>
			/// Beside each place on the tape, the last of the notes (<see cref="Notes"/>) a replay began for
			/// a repetition that keeps no way per turn and first offered a turn there, -1 where there are
			/// none: a first reading that offers a turn there stamps the place (<see cref="Stamp"/>), which
			/// empties it.
			/// </summary>
			/// <remarks>
			/// <para>
			/// A repetition nothing after it can ask a turn back from writes nothing on the tape for a
			/// turn. A turn that came back with ways still open is given back all the same, by whatever
			/// retries around the repetition, and each give-back read from the start of what retries and
			/// called every turn before the way that changed: a refusal after n turns cost n²/2 of them.
			/// So a replay that comes to such a repetition finds or begins its notes at the place
			/// (<see cref="Stamped"/>), writes the turns down as it reads them again (<see cref="Note"/>),
			/// and writes down where the repetition ended (<see cref="Close"/>). A replay after that steps
			/// over them (<see cref="Step"/>).
			/// </para>
			/// <para>
			/// The first reading, the one nearly every text gets, writes the stamp and nothing else. The
			/// place is the way the first turn opens next, not on the tape yet. A replay that comes to a
			/// repetition at a place repeats the reading that stamped it there, so what was written down
			/// there since is of a repetition still on the tape. Several may stand at one place, one inside
			/// another's first turn or one after another whose turns opened no way: the notes of a place
			/// are a list, and a repetition finds its own by its number and where in the text it stood.
			/// </para>
			/// </remarks>
			internal int[] Stamps = new int[17];

			/// <summary>
			/// What replays wrote down for the repetitions they found stamped, eight integers a repetition:
			/// its number, where in the text it first offered a turn, the notes written before it at the
			/// same place (-1 where there are none), where on the tape it ended (below zero until a replay
			/// wrote that down, and -1 while one is writing the turns down), where in the text it ended,
			/// the first way of the last turn written down (-1 where there is none), where the turn whose
			/// first way is the stamped place began, and the stamped place.
			/// </summary>
			/// <remarks>
			/// <para>
			/// Taken one after another for a parse and begun again with it. A stamp empties its place, so
			/// the notes a replay began there before are found by nobody once the place is read again from
			/// the first reading; and the reading of a parse whose refusal is superlinear reads the same
			/// repetitions again and again from the first. Kept, those notes grew with the work of the parse
			/// and not with its tape: an exponential grammar of 191 characters wrote 4 million of them.
			/// So where the notes are full, the ones that can no longer be read are taken back
			/// (<see cref="Reclaim"/>), and the notes grow only where that leaves too few.
			/// </para>
			/// <para>
			/// They never hold more than the larger of 128 repetitions and half the places
			/// <see cref="Stamps"/> has room for (<see cref="MoreNotes"/>): past 1,024 integers, two for every
			/// integer of <see cref="Items"/>, bounded by the tape as its other side arrays are, whatever the
			/// parse reads again. A replay that finds them full even so is handed the first, which is never
			/// found (<see cref="Unfound"/>): it reads every turn again, as the reader that does not step
			/// over turns reads them, and answers the same. Nothing here grows past its bound or throws.
			/// </para>
			/// </remarks>
			internal int[] Notes = new int[64];

			/// <summary>
			/// How much of <see cref="Notes"/> this parse has taken, in repetitions, the first, which is
			/// never found, included.
			/// </summary>
			internal int Noted = 1;

			/// <summary>
			/// The notes nobody can read any more, which are taken again before <see cref="Noted"/> moves on,
			/// linked by their third integer; zero where there are none.
			/// </summary>
			int Free;

			/// <summary>
			/// How many more replays that find the notes full are handed the first without a reclaim:
			/// one that freed too little is not repeated at once, so that the reclaims stay as few as
			/// the repetitions begun.
			/// </summary>
			int Uncollected;

			/// <summary>
			/// The notes handed to a replay where there is no room for its own: the first, never on any
			/// place's list. What is written into them is read by nobody.
			/// </summary>
			const int Unfound = 0;

			#if DOTGRAM_COUNTS

			/// <summary>
			/// Where above zero, the most repetitions <see cref="Notes"/> may hold, in place of the bound,
			/// for a test that has the notes fill. <b>Compiled only under <c>DOTGRAM_COUNTS</c>.</b>
			/// </summary>
			internal static int NotesMost = 0;

			/// <summary>
			/// Replays handed <see cref="Unfound"/>, summed over every parse. <b>Compiled only under
			/// <c>DOTGRAM_COUNTS</c>.</b>
			/// </summary>
			internal static long CountUnfound = 0;

			/// <summary>Times the notes were reclaimed, summed over every parse. <b>Compiled only under <c>DOTGRAM_COUNTS</c>.</b></summary>
			internal static long CountReclaimed = 0;

			#endif

			/// <summary>
			/// The turns a replay wrote down, two integers beside the first way a turn opened: where the turn
			/// began, and the first way of the turn written down before it (-1 where there is none).
			/// </summary>
			/// <remarks>
			/// A turn that opened none needs no place: a replay never stands at it, the way that changed
			/// being in a turn that opened one or past the repetition. A way that is a stamped place may be
			/// the first of turns of several repetitions, so their first turns are written down in their
			/// notes instead.
			/// </remarks>
			internal int[] Turns = new int[32];

			/// <summary>
			/// Stamps the place on the tape where a repetition first offers a turn, in a first reading:
			/// nothing is written down there yet.
			/// </summary>
			/// <remarks>
			/// The stamps have room for one place more than the tape has ways, and grow with it
			/// (<see cref="Grow"/>), so the stamp asks nothing of their length.
			/// </remarks>
			internal void Stamp()
			{
				Stamps[Count] = -1;
			}
			// <stampgrow>

			/// <summary>
			/// More room for the ways and the stamps beside them, together: out of line, so that
			/// <see cref="Open(int, int)"/> stays small enough to be inlined where it is called.
			/// </summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
			void Grow()
			{
				global::System.Array.Resize(ref Items, Items.Length * 2);
				global::System.Array.Resize(ref Stamps, Items.Length / 2 + 1);
			}
			// </stampgrow>

			/// <summary>
			/// The notes of <paramref name="repetition"/>, which a replay comes to at the place on the tape it
			/// reads next and at <paramref name="place"/> in the text: those a replay before it began, or
			/// new ones, where nothing is written down yet.
			/// </summary>
			/// <returns>
			/// The notes, or their complement where they say where the repetition ended, so that the replay
			/// can step over its turns (<see cref="Step"/>). Notes that do not say it have their turns
			/// forgotten: a replay that calls every one of them writes them down from the first again. Where
			/// there is no room for new notes, <see cref="Unfound"/>, which a replay writes into and nobody
			/// finds.
			/// </returns>
			internal int Stamped(int repetition, int place)
			{
				var at    = Cursor;
				var first = Stamps[at];

				// A record is one span of eight, whose length is asked once. The walk ends where the list does,
				// and at notes that are not of this place. None are: a replay asks only at a place the reading it
				// repeats stamped, whose list holds only notes begun there since. Were a list ever to lead to
				// notes freed or begun elsewhere, the repetition is read again from its first turn, rather than
				// stepped by another place's notes or walked round the free list into those nobody finds.
				for (var notes = first; notes > Unfound;)
				{
					var found = new global::System.Span<int>(Notes, notes * 8, 8);

					if (found[7] != at)
						break;

					if (found[0] != repetition || found[1] != place)
					{
						notes = found[2];

						continue;
					}

					if (found[3] >= 0)
						return ~notes;

					// Written down again from the first turn, by this replay.
					found[3] = -1;
					found[5] = -1;

					return notes;
				}

				var made = Free;

				if (made > 0)
					Free = Notes[made * 8 + 2];
				else if (Noted * 8 < Notes.Length)
					made = Noted++;
				else if ((made = MoreNotes()) == Unfound)
					return Unfound;

				var record = new global::System.Span<int>(Notes, made * 8, 8);

				record[0]  = repetition;
				record[1]  = place;
				record[2]  = first;
				record[3]  = -1;
				record[5]  = -1;
				record[7]  = at;
				Stamps[at] = made;

				return made;
			}

			/// <summary>
			/// Notes for a replay that finds none free and no room after the last taken: those a reclaim
			/// frees (<see cref="Reclaim"/>), or room twice as large, or <see cref="Unfound"/>. Out of line: a
			/// replay comes here once for every so many repetitions it begins.
			/// </summary>
			/// <remarks>
			/// <para>
			/// The notes grow where a reclaim freed fewer than half of them, or where they are fewer
			/// than half the ways on the tape, whose stamps a reclaim reads; and only while they are
			/// fewer than 64 or than a quarter of the places <see cref="Stamps"/> has room for. Doubled, they
			/// are then fewer than 128 or than half those places: that is their bound, as large as the tape
			/// they are written beside and no larger.
			/// </para>
			/// <para>
			/// A reclaim reads every place on the tape and every note, and it is made only where the
			/// notes are full: as they are at least a quarter of the places, or a reclaim frees half of
			/// them, or the next quarter of them are handed <see cref="Unfound"/> without one, its cost is
			/// spread over as many repetitions begun as it reads notes.
			/// </para>
			/// </remarks>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
			int MoreNotes()
			{
				if (Uncollected > 0)
				{
					Uncollected--;
					#if DOTGRAM_COUNTS
					CountUnfound++;
					#endif

					return Unfound;
				}

				var room  = Notes.Length / 8;
				var most  = global::System.Math.Max(64, Stamps.Length / 4);
				#if DOTGRAM_COUNTS
				if (NotesMost > 0)
					most = NotesMost;
				#endif
				var freed = Reclaim();

				if ((freed < room / 2 || room < Count / 2) && room < most)
				{
					global::System.Array.Resize(ref Notes, Notes.Length * 2);

					return Noted++;
				}

				// Too few freed for what a reclaim costs: the next quarter are handed the first without one.
				if (freed < room / 4)
					Uncollected = room / 4;

				var made = Free;

				if (made > 0)
				{
					Free = Notes[made * 8 + 2];

					return made;
				}

				#if DOTGRAM_COUNTS
				CountUnfound++;
				#endif

				return Unfound;
			}

			/// <summary>
			/// Frees the notes nobody can read any more, and says how many it freed: what a replay may still
			/// find, on the list of a place on the tape, and what a replay is still writing down, are kept.
			/// </summary>
			/// <remarks>
			/// <para>
			/// A replay finds notes only at a place on the tape (<see cref="Stamped"/>), by its list; so notes
			/// on no list of a place below <see cref="Count"/> are never found again. Those at a place the tape
			/// was cut back to or below are of a reading that is gone: the place is read again from the first
			/// reading, whose stamp empties it, before a replay asks there. Notes a stamp took off their list
			/// are of a reading gone the same way. A list is read only from a place whose last notes say that
			/// they were begun there: a place the tape was cut back past may still name notes another parse
			/// left, or notes since freed.
			/// </para>
			/// <para>
			/// A repetition still reading holds its notes in a local, where no reclaim sees them: it may
			/// stand at a place cut back past while it reads. So notes being written down — from where
			/// <see cref="Stamped"/> or <see cref="Step"/> hands them out until <see cref="Close"/> or
			/// <see cref="Unclose"/> — say so, -1 where the tape's end is written, and are kept wherever
			/// they are. Notes freed say -2 there, and -1 where their place is, which no place's list then
			/// leads to.
			/// </para>
			/// </remarks>
			int Reclaim()
			{
				#if DOTGRAM_COUNTS
				CountReclaimed++;
				#endif

				// Marked by the complement of their repetition's number, which is never below zero.
				for (var at = 0; at < Count; at++)
				{
					for (var notes = Stamps[at]; notes > Unfound && notes < Noted && Notes[notes * 8 + 7] == at && Notes[notes * 8] >= 0;)
					{
						Notes[notes * 8] = ~Notes[notes * 8];
						notes            = Notes[notes * 8 + 2];
					}
				}

				var freed = 0;

				Free = 0;

				// From the last down, so that the first freed is taken first.
				for (var notes = Noted - 1; notes > Unfound; notes--)
				{
					var record = new global::System.Span<int>(Notes, notes * 8, 8);

					if (record[0] < 0)
						record[0] = ~record[0];
					else if (record[3] != -1)
					{
						record[2] = Free;
						record[3] = -2;
						record[7] = -1;
						Free      = notes;
						freed++;
					}
				}

				return freed;
			}

			/// <summary>
			/// Writes down in <paramref name="notes"/> a turn whose first way is <paramref name="turn"/>, after
			/// the turn written down before it.
			/// </summary>
			internal void Note(int notes, int turn, int place)
			{
				// Every turn before it opened no way, so none is written down before it.
				if (turn == Notes[notes * 8 + 7])
					Notes[notes * 8 + 6] = place;
				else
				{
					if (Turns.Length < Items.Length)
						global::System.Array.Resize(ref Turns, Items.Length);

					Turns[turn * 2]     = place;
					Turns[turn * 2 + 1] = Notes[notes * 8 + 5];
				}

				Notes[notes * 8 + 5] = turn;
			}

			/// <summary>
			/// Writes down in <paramref name="notes"/> where the repetition ended, in the text and on the
			/// tape, which says that its turns are written down.
			/// </summary>
			internal void Close(int notes, int place)
			{
				Notes[notes * 8 + 3] = Cursor;
				Notes[notes * 8 + 4] = place;
			}

			/// <summary>
			/// Takes back that the turns in <paramref name="notes"/> are written down (<see cref="Close"/>):
			/// the notes as <see cref="Stamped"/> answered them, their complement where they said it.
			/// </summary>
			internal void Unclose(int notes)
			{
				if (notes < 0)
					notes = ~notes;

				Notes[notes * 8 + 3] = -2;
			}

			/// <summary>
			/// Steps a replay over the turns written down in <paramref name="notes"/>: to where the
			/// repetition ended, where the way that changed is past it; or else to the last turn that began
			/// at or before that way, which is then read again from where it began.
			/// </summary>
			/// <returns>
			/// Where the reading goes on: the place the last turn stepped to began at, which is
			/// <paramref name="place"/> where none was, or the complement of where the repetition ended,
			/// below zero, where the reading leaves it.
			/// </returns>
			/// <remarks>
			/// <para>
			/// The tape ends at the way a retry moved. A turn whose first way is still on it began before
			/// anything changed, so everything read before that turn stands as it was written down. The
			/// walk back passes only turns the retry cut, and they leave the chain here: the turn stepped
			/// to is written down again as it is read, after the one before it, so no turn is walked over
			/// twice. The stamped place is before the way that changed, so the turn that begins there is
			/// never one the retry cut.
			/// </para>
			/// <para>
			/// The place comes back as the answer and not through a reference: a local whose address is
			/// taken is kept in memory for the whole method, and the reader's place is the local every
			/// line of it reads.
			/// </para>
			/// </remarks>
			internal int Step(int notes, int place)
			{
				if (Notes[notes * 8 + 3] < Count)
				{
					Cursor = Notes[notes * 8 + 3];

					return ~Notes[notes * 8 + 4];
				}

				var turn = Notes[notes * 8 + 5];

				while (turn >= Count)
					turn = Turns[turn * 2 + 1];

				if (turn == Notes[notes * 8 + 7])
				{
					place  = Notes[notes * 8 + 6];
					Cursor = turn;
					turn   = -1;
				}
				else if (turn >= 0)
				{
					place  = Turns[turn * 2];
					Cursor = turn;
					turn   = Turns[turn * 2 + 1];
				}

				// Written down again from the turn stepped to, by this replay: what it stepped from is cut.
				Notes[notes * 8 + 3] = -1;
				Notes[notes * 8 + 5] = turn;

				return place;
			}
			// </turnsteps>

			/// <summary>
			/// Opens a record: its length is written when it ends.
			/// </summary>
			/// <remarks>
			/// One number says which rule wrote it and which of that rule's alternatives,
			/// because the walk at the end wants both together and asking twice cost a
			/// switch inside a switch — two jump tables where a record needs one.
			/// </remarks>
			/// <summary>
			/// Opens a record that stands nowhere in particular: where nothing a machine
			/// builds is a span of the input, and no factory it runs asks where it read,
			/// the two positions are two integers written and never looked at.
			/// </summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void Begin(int arm)
			{
				if (LogCount + 2 > Log.Length)
					global::System.Array.Resize(ref Log, Log.Length * 2 + 2);

				Opened = LogCount;
				_number = Records++;
				Log[LogCount++] = 0;
				Log[LogCount++] = arm;
			}

			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void Begin(int arm, int start, int end)
			{
				if (LogCount + 4 > Log.Length)
					global::System.Array.Resize(ref Log, Log.Length * 2 + 4);

				Opened = LogCount;
				_number = Records++;
				Log[LogCount++] = 0;
				Log[LogCount++] = arm;
				Log[LogCount++] = start;
				Log[LogCount++] = end;
			}

			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void Put(int value)
			{
				if (LogCount + 1 > Log.Length)
					global::System.Array.Resize(ref Log, Log.Length * 2 + 1);

				Log[LogCount++] = value;
			}

			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void Put(int a, int b)
			{
				if (LogCount + 2 > Log.Length)
					global::System.Array.Resize(ref Log, Log.Length * 2 + 2);

				Log[LogCount++] = a;
				Log[LogCount++] = b;
			}

			/// <summary>Closes the record: its length goes in front, and it becomes the last.</summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void End(int refs)
			{
				Log[Opened] = LogCount - Opened;
				Last         = _number;
				RefsCount    = refs;
			}

			/// <summary>
			/// The record closed, and named by where it stands rather than by its number:
			/// an extent is the one thing whose value is the record itself, read straight
			/// out of the log by whoever captured it, and never put in a table.
			/// </summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			internal void EndAt(int refs)
			{
				Log[Opened] = LogCount - Opened;
				Last         = Opened;
				RefsCount    = refs;
			}

			/// <summary>
			/// A mark placed or taken away (docs/syntax.md §7.8): a record of its own in the
			/// log, so that what was put back with the log takes its marks with it. The kind
			/// is -1 where the mark opens and -2 where it closes; nothing captures one.
			/// </summary>
			internal void Mark(int kind, int site, int at)
			{
				if (LogCount + 5 > Log.Length)
					global::System.Array.Resize(ref Log, Log.Length * 2 + 5);

				Records++;

				// <marks>
				if (MarkLogCount + 5 > MarkLog.Length)
					global::System.Array.Resize(ref MarkLog, MarkLog.Length * 2);

				MarkLog[MarkLogCount]     = LogCount;
				MarkLog[MarkLogCount + 1] = kind;
				MarkLog[MarkLogCount + 3] = MarkInner;

				if (kind == -1)
				{
					if (MarkDepth == MarkOpen.Length)
						global::System.Array.Resize(ref MarkOpen, MarkOpen.Length * 2);

					MarkLog[MarkLogCount + 2] = MarkOpen[MarkDepth];
					MarkLog[MarkLogCount + 4] = MarkDepth;
					MarkOpen[MarkDepth++]     = LogCount;
					MarkInner                 = MarkLogCount;
				}
				else
				{
					MarkDepth--;
					MarkInner = MarkInner < 0 ? -1 : MarkLog[MarkInner + 3];
				}

				MarkLogCount += 5;

				// </marks>
				Log[LogCount++] = 5;
				Log[LogCount++] = kind;
				Log[LogCount++] = site;
				Log[LogCount++] = at;
				Log[LogCount++] = at;
			}

			// <marks>
			/// <summary>The standing marks as they were when the log was this long.</summary>
			/// <remarks>
			/// Undone in reverse log order, each entry once, which is why this is O(1) amortised rather
			/// than a walk. See <see cref="MarkLog"/> for why a bare stack would not be exact.
			/// </remarks>
			internal void MarksBackTo(int logCount)
			{
				while (MarkLogCount > 0 && MarkLog[MarkLogCount - 5] >= logCount)
				{
					MarkLogCount -= 5;
					MarkInner     = MarkLog[MarkLogCount + 3];

					if (MarkLog[MarkLogCount + 1] == -1)
					{
						MarkOpen[--MarkDepth] = MarkLog[MarkLogCount + 2];
					}
					else
					{
						MarkDepth++;
					}
				}

				if (MarkLogCount < MarkLowest)
					MarkLowest = MarkLogCount;
			}

			/// <summary>
			/// The entry of the innermost mark standing over the record that begins at <paramref name="position"/>:
			/// opened before it and not closed before it; -1 for none.
			/// </summary>
			/// <remarks>
			/// The journal is in log order, so the last entry before the record is found by halving, and
			/// what stands after it is that open, or, after a close, the open the closed one was inside.
			/// </remarks>
			internal int MarkStanding(int position)
			{
				var low   = 0;
				var high  = MarkLogCount / 5 - 1;
				var found = -1;

				while (low <= high)
				{
					var middle = (low + high) >> 1;

					if (MarkLog[middle * 5] < position)
					{
						found = middle;
						low   = middle + 1;
					}
					else
						high = middle - 1;
				}

				if (found < 0)
					return -1;

				var entry = found * 5;

				if (MarkLog[entry + 1] == -1)
					return entry;

				var closed = MarkLog[entry + 3];

				return closed < 0 ? -1 : MarkLog[closed + 3];
			}

			// </marks>
			/// <summary>A capture made inside a repetition, kept until the rule gathers it.</summary>
			internal void Push(int slot, int a, int b)
			{
				if (RefsCount + 3 > Refs.Length)
					global::System.Array.Resize(ref Refs, Refs.Length * 2 + 3);

				Refs[RefsCount++] = slot;
				Refs[RefsCount++] = a;
				Refs[RefsCount++] = b;
			}

			/// <summary>
			/// Writes what was pushed for the given slots since <paramref name="from"/>: how
			/// many, then each one — the record alone where <paramref name="pairs"/> is false,
			/// the start and end where it is true.
			/// </summary>
			internal void Collect(int from, long slots, bool pairs)
			{
				var count = 0;

				for (var at = from; at < RefsCount; at += 3)
					if ((slots & (1L << Refs[at])) != 0)
						count++;

				Put(count);

				for (var at = from; at < RefsCount; at += 3)
					if ((slots & (1L << Refs[at])) != 0)
					{
						if (pairs)
							Put(Refs[at + 1], Refs[at + 2]);
						else
							Put(Refs[at + 1]);
					}
			}
		}

		// <used Refuse_DotGram>
		/// <summary>Records a refusal against the furthest one seen, as the engine's Fail does.</summary>
		static void Refuse_DotGram(ref Failure failure, int at, string[]? expected)
		{
			// <nolooked>
			if (failure.Looking > 0)
				return;
			// </nolooked>
			// <looked>
			if (failure.Looking > 0)
			{
				if (at >= failure.Looked)
					failure.Looked = at + 1;

				return;
			}
			// </looked>

			/*REFUSED*/
			/*REACH*/if (at > failure.Position)
			{
				failure.Position     = at;
				failure.Expected     = expected;
				failure.ExpectedMore?.Clear();
			}
			// <noturn>
			else if (at == failure.Position && expected != null && !ReferenceEquals(expected, failure.Expected))
			{
				// The same set said twice is one thing wanted, not two. A rule refused at the
				// furthest position by several of its alternatives says the same set from
				// each, and a message listing it once is the message; a list holding it
				// several times is a list that grew on a parse that went on to succeed.
				var more = failure.ExpectedMore;

				if (more != null && more.Count > 0 && ReferenceEquals(more[more.Count - 1], expected))
					return;

				Tie_DotGram(ref failure, expected);
			}
			// </noturn>
			// <turn>
			else if (at == failure.Position && expected != null)
			{
				// The same set said twice is one thing wanted, not two — except across the start of
				// a turn of a recovering repetition that began at this place (Failure.Stood): what
				// the turn wants is the turn's, and its element is told it (Expecting_DotGram).
				var turn = failure.Stood == at ? failure.Tied : -1;
				var more = failure.ExpectedMore;

				if (turn < 0 && ReferenceEquals(expected, failure.Expected))
					return;

				if (more != null && more.Count > (turn < 0 ? 0 : turn) && ReferenceEquals(more[more.Count - 1], expected))
					return;

				Tie_DotGram(ref failure, expected);
			}
			// </turn>
		}
		// </used>
		// <furthest>

		// <used Refused_DotGram>
		/// <summary>
		/// A refusal as the reading sees it: recorded where the reading records, and where it is
		/// quiet only how far it got, for the reading that records after it to try the turns
		/// behind shut doors from (Failure.Doors). Inside a look neither, as nothing is recorded there.
		/// </summary>
		[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
		static void Refused_DotGram(ref Failure failure, int at, string[]? expected)
		{
			if (!failure.Quiet)
				Refuse_DotGram(ref failure, at, expected);
			else if (failure.Looking == 0 && at > failure.Position)
				failure.Position = at;
		}
		// </used>
		// </furthest>

		// <used Refuse_DotGram_Over>
		/// <summary>
		/// Records what a choice wanted where the call that begins its widest group refused at the
		/// same place: what that call said there, which the choice's set holds, is dropped for it.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Everything the call recorded here is about the character it began at — its own first
		/// set, or a rule that begins with it, <c>Digit</c> where the choice says
		/// <c>['0'..'9']</c> — which the choice's set holds, so the choice says it once, in its own
		/// words. <paramref name="stood"/> says which of what is here is the call's: all of it
		/// where it is -1, nothing having been recorded here before the call, and otherwise the
		/// sets that tied after the first that many.
		/// </para>
		/// <para>
		/// Where the call's rule says its own refusal (§4's <c>on fail</c>), nothing goes: the
		/// author's words are the whole answer.
		/// </para>
		/// </remarks>
		static void Refuse_DotGram_Over(ref Failure failure, int at, string[] expected, string[] covered, int stood)
		{
			// <nolooked>
			if (failure.Looking > 0)
				return;
			// </nolooked>
			// <looked>
			if (failure.Looking > 0)
			{
				Refuse_DotGram(ref failure, at, expected);

				return;
			}
			// </looked>

			/*REFUSED*/
			if (at == failure.Position && !Spoke_DotGram(failure.Expected) && !Spoke_DotGram(failure.ExpectedMore))
			{
				if (stood < 0)
				{
					failure.Expected = expected;
					failure.ExpectedMore?.Clear();

					return;
				}

				var more = failure.ExpectedMore;

				if (more != null && more.Count > stood)
					Untied_DotGram(more, stood);
			}

			if (at == failure.Position)
			{
				if (ReferenceEquals(failure.Expected, covered))
					failure.Expected = expected;

				var tied = failure.ExpectedMore;

				if (tied != null)
					Untie_DotGram(tied, covered);
			}

			Refuse_DotGram(ref failure, at, expected);
		}
		// </used>

		// <named>
		// <used Refuse_DotGram_Named>
		/// <summary>
		/// Records the name of a rule that reads one lexeme where a call of it refused having read nothing: what
		/// the call recorded there is dropped for the name (docs/syntax.md §7.5).
		/// </summary>
		/// <remarks>
		/// <paramref name="stood"/> says which of what is here is the call's, as for <c>Refuse_DotGram_Over</c>:
		/// all of it where it is -1, and otherwise the sets that tied after the first that many. The name is then
		/// recorded as any set is, so that where the same call refused here before, the name keeps the place it
		/// was first said in, whether the call ran again or a memo answered for it. Where the call named nothing
		/// here — a look of it refused in silence — nothing is said for it either; where the call's rule or one
		/// it reached said its own words here, nothing goes: those words are the whole answer. Words said here
		/// before the call stay whatever the call adds, and win the message as they would have, so only the
		/// call's own sets are looked through, and only where <paramref name="words"/> says the call can record
		/// any (the generator knows): the sets of an identifier over tokens name every word it may be.
		/// </remarks>
		static void Refuse_DotGram_Named(ref Failure failure, int at, string[] expected, int stood, bool words)
		{
			if (failure.Looking > 0 || at != failure.Position)
				return;

			var more = failure.ExpectedMore;

			if (words)
			{
				if (stood < 0 && Spoke_DotGram(failure.Expected))
					return;

				if (more != null)
					for (var own = stood < 0 ? 0 : stood; own < more.Count; own++)
						if (Spoke_DotGram(more[own]))
							return;
			}

			// The name is told to a trace as any set recorded is, so that what the failure holds is one a rule refused with.
			if (stood < 0)
			{
				if (failure.Expected == null && (more == null || more.Count == 0))
					return;

				/*REFUSED*/
				failure.Expected = expected;
				more?.Clear();

				return;
			}

			if (more == null || more.Count <= stood)
				return;

			Untied_DotGram(more, stood);
			Refuse_DotGram(ref failure, at, expected);
		}
		// </used>
		// </named>
		// <namedkinds>

		// <used Refuse_DotGram_NamedKinds>
		/// <summary>
		/// <c>Refuse_DotGram_Named</c> where the parser reads tokens: where what the call recorded here, after
		/// what stood here before it, is said already — every kind of it named by a set that stood here
		/// first — the call adds nothing, and its name is not said for it.
		/// </summary>
		/// <remarks>
		/// A choice over kinds says what its alternatives begin with by their kinds, and a call it says its
		/// set over is dropped for that set (<c>Refuse_DotGram_Over</c>), the call's name with it. Read again
		/// at the same place the call records its kinds again, which the choice's set holds; naming it there
		/// would say the name where it refused a second time and not where it refused once, and a memo of
		/// failures, answering for the second, would say otherwise than the reading without one.
		/// </remarks>
		static void Refuse_DotGram_NamedKinds(ref Failure failure, int at, string[] expected, int stood, bool words)
		{
			if (stood >= 0 && at == failure.Position && failure.ExpectedMore is { } more && more.Count > stood && HeldTies_DotGram(failure.Expected, more, stood))
				return;

			Refuse_DotGram_Named(ref failure, at, expected, stood, words);
		}
		// </used>

		// <used HeldTies_DotGram>
		/// <summary>Whether every item of the sets tied after the first <paramref name="stood"/> is named by the first set or one of those.</summary>
		/// <remarks>
		/// A set that stood here already, the same array, is held whole without its items being looked through: a call
		/// read again at the same place records the very sets it recorded there before, and a refusal at the furthest
		/// place of an expression is that, once for each way into it.
		/// </remarks>
		static bool HeldTies_DotGram(string[]? first, global::System.Collections.Generic.List<string[]> more, int stood)
		{
			for (var at = stood; at < more.Count; at++)
			{
				var set = more[at];

				if (ReferenceEquals(set, first))
					continue;

				var same = false;

				for (var before = 0; !same && before < stood; before++)
					same = ReferenceEquals(more[before], set);

				if (same)
					continue;

				foreach (var item in set)
				{
					var held = first != null && global::System.Array.IndexOf(first, item) >= 0;

					for (var before = 0; !held && before < stood; before++)
						held = global::System.Array.IndexOf(more[before], item) >= 0;

					if (!held)
						return false;
				}
			}

			return true;
		}
		// </used>
		// </namedkinds>
		// <tiedhere>

		// <used TiedHere_DotGram>
		/// <summary>
		/// How many sets tied where the furthest refusal stands, or -1 where nothing is named there: kept before a call
		/// whose record is told apart afterwards (Refuse_DotGram_Named, Refuse_DotGram_Gave). A refusal there that named
		/// nothing — where the reading began, before anything was refused — leaves <c>Expected</c> null and ties what is
		/// named after it; those sets count, or what a call gives back would wipe them.
		/// </summary>
		[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
		static int TiedHere_DotGram(ref Failure failure)
		{
			return /*TIEDHERE*/;
		}
		// </used>
		// </tiedhere>
		// <gave>

		// <used Refuse_DotGram_Gave>
		/// <summary>
		/// After a call of a rule the engine scans first that matched and recorded nothing past where it ended: what it
		/// recorded is given back (docs/syntax.md §7.5: a lexeme that matched does not say what it would have taken next).
		/// </summary>
		/// <remarks>
		/// Kept before the call were three numbers, not the sets: where the furthest refusal moved on inside the call, it
		/// goes back to where it stood with nothing named there, and what was named there before is lost — said again
		/// only where something reads there again. Where it stood still, the sets the call tied there are taken back.
		/// </remarks>
		static void Refuse_DotGram_Gave(ref Failure failure, int at, int outOfInput, int tied)
		{
			var more = failure.ExpectedMore;

			failure.OutOfInput = outOfInput;

			if (failure.Position != at || tied < 0)
			{
				failure.Position = at;
				failure.Expected = null;

				if (more != null && more.Count > 0)
					Untied_DotGram(more, 0);

				return;
			}

			if (more != null && more.Count > tied)
				Untied_DotGram(more, tied);
		}
		// </used>
		// </gave>

		// <used Spoke_DotGram(failure.ExpectedMore)>
		/// <summary>Whether any of the sets that tied holds a rule's own words (<c>Spoke_DotGram(string[])</c>).</summary>
		static bool Spoke_DotGram(global::System.Collections.Generic.List<string[]>? tied)
		{
			if (tied == null)
				return false;

			if (Counting_DotGram(tied))
				return ((TieList_DotGram)tied).Worded > 0;
			// <counted>

			#if DOTGRAM_COUNTS
			TiesVisited_DotGram += tied.Count;
			#endif
			// </counted>

			foreach (var one in tied)
				if (Spoke_DotGram(one))
					return true;

			return false;
		}
		// </used>
		""";
}
