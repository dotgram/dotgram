using System;
using System.Collections.Generic;
using System.Text;

namespace DotGram.Grammar.Emit;

/// <summary>Indent-aware output for generated code, including bodies written into a shared destination.</summary>
sealed class Writer(int depth)
{
	readonly StringBuilder _text = new();

	int _depth = depth;

	/// <summary>
	/// Which state of its machine this writer is the body of, or -1 where it is not one: the
	/// index the machine keeps its states by, so that a state's edges are found by number rather
	/// than by hashing the writer (Machine.Graph).
	/// </summary>
	internal int State = -1;

	readonly string? _observing;

	/// <summary>Observes a substring within written lines without retaining their text.</summary>
	public Writer(int depth, string observing) : this(depth)
	{
		_observing = observing;
	}

	public bool Observed { get; private set; }

	bool Observe(string text)
	{
		if (_observing is null)
			return false;

		Observed = Observed || text.Contains(_observing, StringComparison.Ordinal);
		return true;
	}

	/// <summary>How far in the next line will be written — what a nested writer starts at.</summary>
	public int Depth => _depth;

	/// <summary>The insertion position after everything already written.</summary>
	public int Length => _text.Length;

	/// <summary>What was written from <paramref name="start"/> on, as it stands.</summary>
	public string Since(int start)
	{
		return _text.ToString(start, _text.Length - start);
	}

	/// <summary>Drops what was written from <paramref name="start"/> on.</summary>
	public void Cut(int start)
	{
		_text.Length = start;
	}

	/// <summary>One line at the current depth, ending in no whitespace.</summary>
	/// <remarks>
	/// Nothing the generator writes ends in whitespace: a blank line is an ending and not an
	/// indentation followed by one, and a run of `case 'a': ` built a label at a time loses the
	/// space it was built with. Generated code is committed as snapshots that have to be the
	/// generator's output to the byte, and with `trim_trailing_whitespace` set every one of
	/// them was an editor save away from failing.
	/// </remarks>
	public void Line(string text = "")
	{
		if (Observe(text))
			return;

		var length = text.Length;

		while (length > 0 && text[length - 1] is ' ' or '\t')
			length--;

		if (length == 0)
			_text.EndLine();
		else
			_text.Append('\t', _depth).Append(text, 0, length).EndLine();
	}

	/// <summary>Inserts a declaration before an existing body and returns the next insertion position.</summary>
	public int InsertLine(int at, string text)
	{
		if (Observe(text))
			return at;

		var length = text.Length;

		while (length > 0 && text[length - 1] is ' ' or '\t')
			length--;

		if (length > 0)
		{
			for (var i = 0; i < _depth; i++)
				_text.Insert(at++, '\t');

			_text.Insert(at, length == text.Length ? text : text.Substring(0, length));
			at += length;
		}

		_text.Insert(at, Lines.Ending);

		return at + Lines.Ending.Length;
	}

	/// <summary>Checks emitted text without materializing a copy of the buffer.</summary>
	public bool Contains(string value, int start)
	{
		if (value.Length == 0)
			return true;

		foreach (var _ in Occurrences(value, start))
			return true;

		return false;
	}

	/// <summary>
	/// Whether the text written, and the methods set apart for files of their own, names <paramref name="name"/> as a word of its own: not as a
	/// part of a longer identifier. Without materializing a copy of the buffer.
	/// </summary>
	public bool Names(string name)
	{
		foreach (var at in Occurrences(name, 0))
		{
			var before = at == 0 || !Continues(_text[at - 1]);
			var after  = at + name.Length == _text.Length || !Continues(_text[at + name.Length]);

			if (before && after)
				return true;
		}

		foreach (var methods in _apart)
			for (var at = methods.IndexOf(name, StringComparison.Ordinal); at >= 0; at = methods.IndexOf(name, at + 1, StringComparison.Ordinal))
				if ((at == 0 || !Continues(methods[at - 1])) && (at + name.Length == methods.Length || !Continues(methods[at + name.Length])))
					return true;

		return false;

		static bool Continues(char c)
		{
			return char.IsLetterOrDigit(c) || c == '_';
		}
	}

	/// <summary>How much of the buffer a search copies out at a time.</summary>
	const int SearchBlock = 1 << 16;

	/// <summary>Where <paramref name="value"/> begins in the text written, from <paramref name="start"/> on.</summary>
	/// <remarks>
	/// The builder's indexer finds its chunk by walking back from the last one at every call, so
	/// a search by index over a file of several megabytes costs the length times the chunk count:
	/// it took most of the generator's time over the SQL grammars. The search copies the text out
	/// a block at a time instead, each block overlapping the last by one less than the value, and
	/// keeps no copy of the whole.
	/// </remarks>
	IEnumerable<int> Occurrences(string value, int start)
	{
		var buffer = new char[Math.Max(SearchBlock, 2 * value.Length)];

		for (var from = start; from <= _text.Length - value.Length;)
		{
			var count = Math.Min(buffer.Length, _text.Length - from);
			var last  = count - value.Length;

			_text.CopyTo(from, buffer, 0, count);

			for (var at = 0; at <= last; at++)
			{
				if (buffer[at] != value[0])
					continue;

				var length = 1;

				while (length < value.Length && buffer[at + length] == value[length])
					length++;

				if (length == value.Length)
					yield return from + at;
			}

			from += last + 1;
		}
	}

	/// <summary>A line written exactly as given, at no indent at all.</summary>
	/// <remarks>
	/// For the two things whose column is the point rather than an accident: a `#line`
	/// directive, and the line under one, which is padded out to the column the grammar
	/// had so that a C# error lands where the author wrote the code (§7.6).
	/// </remarks>
	public void Exactly(string text)
	{
		if (!Observe(text))
			_text.AppendEndingWith(text);
	}

	/// <summary>A single indented line — the body of an <c>if</c> without braces.</summary>
	public void Then(string text)
	{
		_depth++;
		Line(text);
		_depth--;
	}

	public IDisposable Block(string header)
	{
		// A block with no header is one that opens under the line before it — the body of
		// an `if`, a state under its label. Writing the empty header would put a blank line
		// between the two, which is exactly where the brace should not be.
		if (header.Length > 0)
			Line(header);

		Line("{");
		_depth++;

		return new Closer(this);
	}

	/// <summary>Indents what follows, without braces around it — a switch section.</summary>
	public IDisposable Indent()
	{
		_depth++;

		return new Outdenter(this);
	}

	public void Append(Writer other)
	{
		if (_observing is null)
			_text.Append(other._text);
		else
			Observe(other.ToString());
	}

	/// <summary>Adds a small header before an already emitted body without copying the body.</summary>
	public void Prepend(Writer header)
	{
		var text = header.ToString();
		if (!Observe(text))
			_text.Insert(0, text);
	}

	/// <summary>
	/// Writes text that is already laid out, each line at the current depth.
	/// </summary>
	/// <remarks>
	/// Raw literals may use LF or CRLF depending on how the generator source was saved.
	/// Read their line ranges directly and emit CRLF, without copying the whole block to
	/// normalize its endings or to append a final ending.
	/// </remarks>
	public void Write(string text)
	{
		AppendLines(text, 0, normalize: true);
	}

	/// <summary>Appends another writer's text, shifted in to this one's depth.</summary>
	/// <remarks>
	/// Everything but a <c>#line</c> region. Inside one the column is the point — it is
	/// what puts a C# error under the code the author wrote (§7.6) — so shifting those
	/// lines in would move every error one tab to the right of where it belongs.
	/// </remarks>
	public void AppendIndented(Writer other, int extra = 1)
	{
		AppendLines(other.ToString(), extra);
	}

	/// <summary>Appends line ranges, optionally normalizing raw text and closing its last line.</summary>
	/// <remarks>
	/// Read in place rather than split: every state of every machine is appended this way, and
	/// an array of lines and a string for each was most of what writing a parser allocated.
	/// </remarks>
	void AppendLines(string text, int extra, bool normalize = false)
	{
		if (Observe(text))
			return;

		var kept = false;
		var at   = 0;

		for (;;)
		{
			var end = normalize
				? text.IndexOf('\n', at)
				: text.IndexOf(Lines.Ending, at, StringComparison.Ordinal);
			var final = end < 0;

			if (final)
			{
				// Preserve Write's final-line convention, including the extra blank line
				// for raw text ending in a bare LF rather than CRLF.
				if (!normalize || text.EndsWith(Lines.Ending, StringComparison.Ordinal))
					break;

				end = text.Length;
			}

			var length = end - at;

			if (normalize && !final && length > 0 && text[end - 1] == '\r')
				length--;

			if (Leads(text, at, length, "#line"))
				kept = !Leads(text, at, length, "#line default");

			// Inside a `#line` region the text is the author's C#, copied as it was written:
			// its columns are what put an error under the code (§7.6), and a verbatim string
			// in it may hold whitespace that means something. Everything else is the
			// generator's, and loses whatever it would have ended in.
			if (!kept)
				while (length > 0 && text[at + length - 1] is ' ' or '\t')
					length--;

			if (length == 0)
				_text.EndLine();
			else if (kept || Leads(text, at, length, "#line default"))
				_text.Append(text, at, length).EndLine();
			else
				_text.Append('\t', _depth + extra).Append(text, at, length).EndLine();

			if (final)
				break;

			at = end + (normalize ? 1 : Lines.Ending.Length);
		}

		static bool Leads(string text, int at, int length, string prefix)
		{
			return length >= prefix.Length && string.CompareOrdinal(text, at, prefix, 0, prefix.Length) == 0;
		}
	}

	/// <summary>A sink for complete method/reader groups; host fields never use this path.</summary>
	public Func<string, bool>? SeparateMethods { get; set; }

	public void Methods(string text)
	{
		if (SeparateMethods?.Invoke(text) == true)
			_apart.Add(text);
		else
			Write(text);
	}

	/// <summary>What <see cref="SeparateMethods"/> took, which is text written all the same: <see cref="Names"/> reads it.</summary>
	readonly List<string> _apart = [];

	/// <summary>
	/// Makes internal the static methods written since <paramref name="from"/> at
	/// <paramref name="depth"/> whose names are in <paramref name="names"/>: what a generic class's
	/// members need for the class around it to call them, and nothing more, so that the rest stay
	/// private and an analysis of unused members still sees them.
	/// </summary>
	public void Expose(int from, int depth, System.Collections.Generic.ICollection<string> names)
	{
		if (names.Count == 0)
			return;

		var start  = Math.Max(0, from - Lines.Ending.Length);
		var head   = Lines.Ending + new string('\t', depth) + "static ";
		var text   = _text.ToString(start, _text.Length - start);
		var result = new StringBuilder(text.Length + 64);
		var at     = 0;

		while (true)
		{
			var found = text.IndexOf(head, at, StringComparison.Ordinal);

			if (found < 0)
				break;

			var open  = text.IndexOf('(', found + head.Length);
			var end   = text.IndexOf('\n', found + Lines.Ending.Length);
			var space = open < 0 ? -1 : text.LastIndexOf(' ', open);
			var name  = open < 0 || (end >= 0 && open > end) || space < found ? "" : text.Substring(space + 1, open - space - 1);

			result.Append(text, at, found - at);
			result.Append(names.Contains(name) ? Lines.Ending + new string('\t', depth) + "internal static " : head);
			at = found + head.Length;
		}

		result.Append(text, at, text.Length - at);
		_text.Length = start;
		_text.Append(result);
	}

	public override string ToString()
	{
		return _text.ToString();
	}

	sealed class Closer(Writer writer) : IDisposable
	{
		public void Dispose()
		{
			writer._depth--;
			writer.Line("}");
		}
	}

	sealed class Outdenter(Writer writer) : IDisposable
	{
		public void Dispose()
		{
			writer._depth--;
		}
	}
}
