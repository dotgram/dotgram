namespace LayoutProbe;

/// <summary>
/// The run-time half of line containers, written by hand where a generator would write it: the stack of
/// open containers, the step to the next line that reads their prefixes, and its lazy sibling.
/// </summary>
/// <remarks>
/// <para>
/// A container is opened by <c>Body within Prefix</c>. While its body is read, every step to the next line
/// (<see cref="NewLine"/>) reads the prefix of every open container, outermost first, and fails where one
/// of them is not there: the body's text ends at that line break. <see cref="LazyLine"/> is the step a
/// paragraph may take instead: it reads the prefixes that are there and stops at the first that is not.
/// </para>
/// <para>
/// Nothing here is state a parse has to undo. The stack is scoped by the construct (pushed where it is
/// entered, popped on every way out, <see cref="Enter"/>, <see cref="Leave"/>, <see cref="Abort"/>), and
/// what a line break answers is a function of its position and of the stack, kept for the last line break
/// asked about and worked out again where another one is asked.
/// </para>
/// <para>
/// The text read is the source with every tab spread to its tab stop (<see cref="Shadow"/>), so a column
/// is a character and a prefix that ends inside a tab ends between two spaces.
/// </para>
/// </remarks>
public sealed class Layout
{
	/// <summary>The text the parser reads.</summary>
	public readonly string Text;

	readonly int _length;

	/// <summary>A prefix written as a rule of the grammar: from a position to where it ended, or -1.</summary>
	public Func<int, int>[] Rules = [];

	/// <summary>
	/// For a ladder that shows what they are for: a blank line is asked of every indentation container in
	/// turn, and nothing is kept about the last line break.
	/// </summary>
	public static bool Plain = Environment.GetEnvironmentVariable("LAYOUT_PLAIN") == "1";

	// ---- the open containers --------------------------------------------------------------------

	/// <summary>The columns an indentation container asks of every later line, or -1 for one whose prefix is a rule.</summary>
	int[] _width = new int[16];

	/// <summary>The rule a container's prefix is, or -1.</summary>
	int[] _rule = new int[16];

	/// <summary>A rule that lets a line through an indentation container without its indentation (a look, reading nothing), or -1.</summary>
	int[] _look = new int[16];

	/// <summary>The widths of the indentation containers up to and including this one, summed.</summary>
	long[] _summed = new long[16];

	/// <summary>Where the body of a container began.</summary>
	int[] _opened = new int[16];

	/// <summary>
	/// The first container, in the run of indentation containers this one ends, for which a blank line is
	/// blank whole: it reads all of the line's white space, not its width of it. -1 where the run has none.
	/// </summary>
	int[] _whole = new int[16];

	int _depth;

	/// <summary>The containers whose prefix is a rule, by index, in order: where a blank line stops passing.</summary>
	int[] _markers = new int[16];

	int _markerCount;

	// ---- the constructs being read ----------------------------------------------------------------

	/// <summary>For each construct being read: how many containers were open where it began, and where that was.</summary>
	int[] _marks = new int[16], _markAt = new int[16];

	int _markCount;

	// ---- the last line break asked about -----------------------------------------------------------

	/// <summary>The line break the answers below are about, or -1.</summary>
	int _break = -1;

	/// <summary>How many containers the answers were worked out for.</summary>
	int _computed;

	/// <summary>How many of those are still the containers they were then.</summary>
	int _valid;

	/// <summary>How many prefixes matched, outermost first.</summary>
	int _matched;

	/// <summary>Where the line stood after each number of prefixes, up to <see cref="_matched"/>.</summary>
	int[] _after = new int[17];

	/// <summary>A run of indentation containers a blank line passed at once: [from, to), from where, and where the line ends.</summary>
	int _blankFrom = -1, _blankTo, _blankAt, _blankEnd;

	// ---- lines ---------------------------------------------------------------------------------

	readonly int[] _lineStarts;

	// ---- counted --------------------------------------------------------------------------------

	/// <summary>Line breaks whose prefixes were worked out.</summary>
	public long Lines;

	/// <summary>Line breaks answered from what was kept.</summary>
	public long Kept;

	/// <summary>Prefixes tried.</summary>
	public long Tries;

	/// <summary>Characters the prefixes read.</summary>
	public long Read;

	/// <summary>Blank lines that passed a run of indentation containers at once.</summary>
	public long Passed;

	/// <summary>Containers opened.</summary>
	public long Opened;

	/// <summary>The deepest the containers were.</summary>
	public int Deepest;

	public Layout(string text)
	{
		Text    = text;
		_length = text.Length;

		var starts = new List<int> { 0 };

		for (var at = 0; at < text.Length; at++)
		{
			var one = text[at];

			if (one == '\n' || one == '\r' && !(at + 1 < text.Length && text[at + 1] == '\n'))
				starts.Add(at + 1);
		}

		_lineStarts = [.. starts];
	}

	public int Depth => _depth;

	public int Open => _markCount;

	// ---- positions and lines -----------------------------------------------------------------------

	/// <summary>The line a position is on, from 1.</summary>
	public int LineOf(int position)
	{
		var found = Array.BinarySearch(_lineStarts, position);

		return found >= 0 ? found + 1 : ~found;
	}

	/// <summary>Where the line a position is on begins.</summary>
	public int LineStart(int position)
	{
		return _lineStarts[LineOf(position) - 1];
	}

	/// <summary>How long the line break at a position is: 0 where none stands there.</summary>
	int Break(int position)
	{
		if (position >= _length)
			return 0;

		var one = Text[position];

		if (one == '\n')
			return 1;

		if (one == '\r')
			return position + 1 < _length && Text[position + 1] == '\n' ? 2 : 1;

		return 0;
	}

	bool EndsLine(int position)
	{
		return position >= _length || Text[position] is '\n' or '\r';
	}

	// ---- the construct: entered, left, given up ----------------------------------------------------

	/// <summary>What the constructs did, in order, where a run asks for it.</summary>
	public List<string>? Trace;

	/// <summary>A construct that may open a container begins: remembers how many are open.</summary>
	/// <param name="at">Where the construct begins.</param>
	public bool Enter(int at)
	{
		Trace?.Add($"enter  at {at} marks {_markCount} depth {_depth}");

		if (_markCount == _marks.Length)
		{
			Array.Resize(ref _marks, _markCount * 2);
			Array.Resize(ref _markAt, _markCount * 2);
		}

		_marks[_markCount]    = _depth;
		_markAt[_markCount++] = at;

		return true;
	}

	/// <summary>The construct was read: its container is closed.</summary>
	public bool Leave()
	{
		Trace?.Add($"leave  marks {_markCount} depth {_depth}");

		if (_markCount == 0)
			throw new InvalidOperationException("A construct was left that was not entered:\n" + string.Join("\n", Trace ?? []));

		Close(_marks[--_markCount]);

		return true;
	}

	/// <summary>The construct failed: its container is closed, and the failure stands.</summary>
	/// <remarks>
	/// Asked wherever the construct fails, also where it was never entered: a reader that can tell from
	/// the next character that the construct does not begin here does not ask <see cref="Enter"/> at all,
	/// and still comes by here. A construct is told from the ones around it by where it began, which
	/// differs from theirs because each reads its opening before the next one inside it begins.
	/// </remarks>
	/// <param name="at">Where the construct began.</param>
	public bool Abort(int at)
	{
		Trace?.Add($"abort  at {at} marks {_markCount} depth {_depth}");

		if (_markCount > 0 && _markAt[_markCount - 1] == at)
			Close(_marks[--_markCount]);

		return false;
	}

	void Close(int depth)
	{
		_depth = depth;

		while (_markerCount > 0 && _markers[_markerCount - 1] >= depth)
			_markerCount--;
	}

	/// <summary>
	/// <c>within indent</c>: every later line begins with as many columns of white space as lie between where
	/// the line began, for the text around, and where the body begins. A blank line passes.
	/// </summary>
	/// <remarks>
	/// What a blank line is left with has two answers among the reference implementations of CommonMark, and
	/// both are prefixes one can write. <c>within indent</c> reads its width of the line's white space where
	/// there is that much (cmark's list items, and every implementation's indented code);
	/// <c>within (Blank | indent)</c> reads all of it (commonmark.js's list items), which is
	/// <paramref name="blankWhole"/> here.
	/// </remarks>
	/// <param name="position">Where the body begins.</param>
	/// <param name="look">A rule that lets a line through without the indentation, or -1.</param>
	/// <param name="blankWhole">A blank line is read whole.</param>
	public bool PushIndent(int position, int look = -1, bool blankWhole = false)
	{
		Push(position - ContentStart(position), -1, look, position, blankWhole);

		return true;
	}

	/// <summary><c>within Rule</c>: every later line begins with what the rule reads.</summary>
	public bool PushRule(int position, int rule)
	{
		Push(-1, rule, -1, position, false);

		return true;
	}

	void Push(int width, int rule, int look, int position, bool blankWhole)
	{
		Trace?.Add($"push   at {position} width {width} rule {rule} depth {_depth}");

		if (_depth == _width.Length)
		{
			var size = _depth * 2;

			Array.Resize(ref _width, size);
			Array.Resize(ref _rule, size);
			Array.Resize(ref _look, size);
			Array.Resize(ref _summed, size);
			Array.Resize(ref _opened, size);
			Array.Resize(ref _whole, size);
			Array.Resize(ref _after, size + 1);
		}

		// What was kept about a line break was worked out for the containers below this one.
		if (_valid > _depth)
			_valid = _depth;

		var below = _depth > 0 ? _summed[_depth - 1] : 0;

		_width[_depth]  = width;
		_rule[_depth]   = rule;
		_look[_depth]   = look;
		_summed[_depth] = below + Math.Max(width, 0);
		_opened[_depth] = position;

		var before = _depth > 0 && _rule[_depth - 1] < 0 ? _whole[_depth - 1] : -1;

		_whole[_depth] = rule >= 0 ? -1 : before >= 0 ? before : blankWhole ? _depth : -1;

		if (rule >= 0)
		{
			if (_markerCount == _markers.Length)
				Array.Resize(ref _markers, _markerCount * 2);

			_markers[_markerCount++] = _depth;
		}

		_depth++;
		Opened++;

		if (_depth > Deepest)
			Deepest = _depth;
	}

	/// <summary>Where the line a position is on begins for the innermost open container.</summary>
	int ContentStart(int position)
	{
		var start = LineStart(position);

		if (_depth == 0)
			return start;

		// Opened on this line: its body began here.
		if (_opened[_depth - 1] >= start)
			return _opened[_depth - 1];

		// Entered by a line break: after the prefixes that were read there.
		var end = start - 1;

		if (end > 0 && Text[end] == '\n' && Text[end - 1] == '\r')
			end--;

		Line(end);

		return After(Math.Min(_matched, _depth));
	}

	// ---- the step to the next line ------------------------------------------------------------------

	/// <summary>
	/// <c>newline</c>: a line break and, after it, the prefix of every open container, outermost first. It
	/// fails where a prefix is not there, and where nothing follows the line break.
	/// </summary>
	public bool NewLine(ref int position)
	{
		var length = Break(position);

		if (length == 0 || position + length >= _length)
			return false;

		if (_depth == 0)
		{
			position += length;

			return true;
		}

		Line(position);

		if (_matched < _depth)
			return false;

		position = After(_depth);

		return true;
	}

	/// <summary>
	/// <c>lazyline</c>: a line break after which the open containers are not all continued. It reads the line
	/// break and the prefixes that are there, up to the first that is not.
	/// </summary>
	public bool LazyLine(ref int position)
	{
		var length = Break(position);

		if (length == 0 || position + length >= _length || _depth == 0)
			return false;

		Line(position);

		if (_matched >= _depth)
			return false;

		position = After(_matched);

		return true;
	}

	/// <summary>Where the line after the kept line break stood after a number of prefixes.</summary>
	int After(int prefixes)
	{
		if (_blankFrom >= 0 && prefixes > _blankFrom && prefixes < _blankTo)
			return Blank(prefixes);

		return _after[prefixes];
	}

	/// <summary>Where a blank line stands after the indentation containers of its run up to a number of prefixes.</summary>
	int Blank(int prefixes)
	{
		var whole = _whole[_blankTo - 1];

		if (whole >= 0 && prefixes > whole)
			return _blankEnd;

		var asked = _summed[prefixes - 1] - (_blankFrom > 0 ? _summed[_blankFrom - 1] : 0);

		return (int)Math.Min(_blankAt + asked, _blankEnd);
	}

	/// <summary>Works out what the line break at a position answers for the open containers, unless it is what was kept.</summary>
	void Line(int at)
	{
		if (!Plain && _break == at && _depth <= _valid && _depth <= _computed)
		{
			Kept++;

			return;
		}

		Lines++;

		_break     = at;
		_computed  = _depth;
		_valid     = _depth;
		_blankFrom = -1;

		var position = at + Break(at);
		var spaces   = -1;        // where the white space at `position` ends, once looked for
		var index    = 0;

		_after[0] = position;

		while (index < _depth)
		{
			if (_rule[index] >= 0)
			{
				Tries++;

				var end = Rules[_rule[index]](position);

				if (end < 0)
					break;

				Read += end - position;

				if (end > position)
					spaces = -1;

				position        = end;
				_after[++index] = position;

				continue;
			}

			if (spaces < position)
			{
				spaces = position;

				while (spaces < _length && Text[spaces] == ' ')
					spaces++;

				Read += spaces - position;
			}

			// A blank line passes every indentation container up to the next one whose prefix is a rule.
			if (EndsLine(spaces) && Plain)
			{
				Tries++;

				position        = _whole[index] >= 0 && _whole[index] <= index ? spaces : Math.Min(position + _width[index], spaces);
				_after[++index] = position;

				continue;
			}

			if (EndsLine(spaces))
			{
				var stop = NextMarker(index);

				_blankFrom = index;
				_blankTo   = stop;
				_blankAt   = position;
				_blankEnd  = spaces;

				position      = Blank(stop);
				index         = stop;
				_after[index] = position;

				Passed++;

				continue;
			}

			Tries++;

			if (spaces - position >= _width[index])
			{
				position        += _width[index];
				_after[++index]  = position;

				continue;
			}

			if (_look[index] >= 0 && Rules[_look[index]](position) >= 0)
			{
				_after[++index] = position;

				continue;
			}

			break;
		}

		_matched = index;
	}

	/// <summary>The first container at or after an index whose prefix is a rule, or the number of containers.</summary>
	int NextMarker(int index)
	{
		int low = 0, high = _markerCount;

		while (low < high)
		{
			var middle = (low + high) >> 1;

			if (_markers[middle] < index)
				low = middle + 1;
			else
				high = middle;
		}

		return low < _markerCount ? _markers[low] : _depth;
	}
}
