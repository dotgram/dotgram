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
/// A prefix is a rule of the grammar, <c>indent</c>, or a choice of rules with <c>indent</c> as its last
/// alternative (<see cref="Use"/>): <c>QuoteMark</c>, <c>indent</c>, <c>Blank | indent</c>. A rule of a prefix
/// reads a bounded stretch but for runs of one class, and a run is read once a line (<see cref="AfterSpaces"/>).
/// </para>
/// <para>
/// Where the grammar has trivia, a line that trivia reads whole does not count (<see cref="Skipping"/>): the
/// step to the next line passes it, whatever stands at its beginning, and no container ends at it.
/// </para>
/// <para>
/// Nothing here is state a parse has to undo. The stack is scoped by the construct (pushed where it is
/// entered, popped on every way out, <see cref="Enter"/>, <see cref="Leave"/>, <see cref="Abort"/>), and
/// what a line answers is a function of where it begins and of the stack, kept for the last line asked
/// about and worked out again where another one is asked.
/// </para>
/// <para>
/// What a line costs is what its prefixes read. A prefix that reads nothing leaves the line where it stood,
/// so what it answered there it answers for every container that has it: a rule is asked once at a place,
/// and the containers of prefixes that read nothing there are passed over together. A blank line passes a
/// row of <c>indent</c> containers by arithmetic. And an <c>indent</c> of no width is no container at all.
/// </para>
/// </remarks>
public sealed class Layout
{
	/// <summary><c>indent</c>, where it stands as an alternative of a prefix.</summary>
	public const int Indent = -1;

	/// <summary>An <c>indent</c> of no width, as an alternative: it is there on every line and reads nothing.</summary>
	const int Nothing = -2;

	/// <summary>
	/// A run of spaces and then a rule, as an alternative of a prefix: <c>' '* &amp; Rule</c>, the shape of
	/// "the rest of this line is blank".
	/// </summary>
	/// <remarks>
	/// Said apart from a rule that begins with the run because of what it costs. A scanner that keeps where a
	/// run of a class ended, as the generator's readers do for a run read from inside one already read, reads
	/// such a prefix in a step at every container that asks it on a line; a rule asked through the grammar's
	/// published reader scans the run again from each of them, which is the line's length a container.
	/// </remarks>
	public static int AfterSpaces(int rule)
	{
		return -3 - rule;
	}

	/// <summary>The text the parser reads.</summary>
	public readonly string Text;

	readonly int _length;

	/// <summary>The rules of the grammar that prefixes are made of: from a position to where the rule ended, or -1.</summary>
	Func<int, int>[] _rules = [];

	/// <summary>
	/// The prefixes of the grammar's <c>within</c> constructs, by number: the alternatives of each in order, a
	/// rule's number or <see cref="Indent"/>. After them, for each choice that has <c>indent</c> in it, the
	/// same choice for a container whose <c>indent</c> has no width.
	/// </summary>
	int[][] _prefixes = [[Indent]];

	/// <summary>By prefix: whether it is <c>indent</c> alone, and whether <c>indent</c> is one of its alternatives.</summary>
	bool[] _alone = [true], _indents = [true];

	/// <summary>By prefix: whether an alternative of it reads the run of spaces a line stands in.</summary>
	bool[] _spaced = [true];

	/// <summary>By prefix: the one a container gets whose <c>indent</c> has no width; -1 where there is none to get.</summary>
	int[] _widthless = [-1];

	/// <summary>
	/// The lines that do not count, where the rule that says <c>newline</c> has trivia: from where a line
	/// begins (or from a place in it) to its end, where trivia reads all of that; -1 where it does not. Null
	/// where there is no trivia, and every line counts.
	/// </summary>
	Func<int, int>? _trivial;

	/// <summary>
	/// For a ladder that shows what they are for: every container is asked in turn at every line, a rule is
	/// asked again wherever it is met, an <c>indent</c> of no width is a container, and nothing is kept about
	/// the last line.
	/// </summary>
	public static bool Plain = Environment.GetEnvironmentVariable("LAYOUT_PLAIN") == "1";

	// ---- the open containers --------------------------------------------------------------------

	/// <summary>The prefix each container asks of every later line.</summary>
	int[] _prefix = new int[16];

	/// <summary>The columns its <c>indent</c> asks for; 0 where its prefix has none.</summary>
	int[] _width = new int[16];

	/// <summary>The widths of the containers whose prefix is <c>indent</c> alone, summed up to and including this one.</summary>
	long[] _summed = new long[16];

	/// <summary>Where the body of a container began.</summary>
	int[] _opened = new int[16];

	int _depth;

	/// <summary>By prefix: which containers have it, by index, in order.</summary>
	int[][] _where = [new int[16]];

	int[] _whereCount = [0];

	// ---- the constructs being read ----------------------------------------------------------------

	/// <summary>For each construct being read: how many containers were open where it began, and where that was.</summary>
	int[] _marks = new int[16], _markAt = new int[16];

	int _markCount;

	// ---- what a rule answered at the place it was last asked -----------------------------------------

	int[] _askedAt = [], _answer = [];

	// ---- the lines that do not count after the last line break asked about ---------------------------

	int _skipFrom = -1, _skipTo;

	// ---- the last line asked about -----------------------------------------------------------------

	/// <summary>Where the line the answers below are about begins, or -1.</summary>
	int _line = -1;

	/// <summary>How many containers the answers were worked out for.</summary>
	int _computed;

	/// <summary>How many of those are still the containers they were then.</summary>
	int _valid;

	/// <summary>How many prefixes matched, outermost first.</summary>
	int _matched;

	/// <summary>There is no such line: the input ended.</summary>
	bool _none;

	/// <summary>Where the line stood after a number of prefixes, written down wherever that place changed.</summary>
	int[] _stepIndex = new int[17], _stepAt = new int[17];

	int _steps;

	/// <summary>A row of <c>indent</c> containers a blank line passed at once: [from, to), from where, and where the line ends.</summary>
	int _blankFrom = -1, _blankTo, _blankAt, _blankEnd;

	/// <summary>By prefix: known to read nothing at <see cref="_nothingAt"/>, whatever the container's width.</summary>
	bool[] _nothing = [false];

	int _nothingAt = -1;

	// ---- lines ---------------------------------------------------------------------------------

	readonly int[] _lineStarts;

	// ---- counted --------------------------------------------------------------------------------

	/// <summary>Lines whose prefixes were worked out.</summary>
	public long Lines;

	/// <summary>Lines answered from what was kept.</summary>
	public long Kept;

	/// <summary>Prefixes tried: containers asked, one by one.</summary>
	public long Tries;

	/// <summary>Rules asked, not counting an answer kept for the place.</summary>
	public long Asks;

	/// <summary>Characters the prefixes read.</summary>
	public long Read;

	/// <summary>Blank lines that passed a row of <c>indent</c> containers at once.</summary>
	public long Passed;

	/// <summary>Times the containers of prefixes that read nothing were passed over together.</summary>
	public long Skipped;

	/// <summary>Containers opened.</summary>
	public long Opened;

	/// <summary>Constructs whose <c>indent</c> had no width, and so opened no container.</summary>
	public long Unopened;

	/// <summary>Containers opened on a line that <c>lazyline</c> came to: none, in a grammar the proposal accepts.</summary>
	public long OpenedOnLazyLine;

	/// <summary>Times trivia was asked whether it reads a line whole.</summary>
	public long Trivial;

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

	/// <summary>The prefixes of the grammar and the rules they are made of. Without it there is one prefix, <c>indent</c>.</summary>
	public Layout Use(int[][] prefixes, Func<int, int>[] rules)
	{
		var all       = new List<int[]>(prefixes);
		var widthless = new List<int>();

		foreach (var prefix in prefixes)
		{
			// indent stands last: then a prefix that read nothing on a line read nothing whatever its container's width,
			// and one answer serves every container that has it.
			if (prefix.Length == 0 || prefix.Any(one => one == Nothing || one >= rules.Length || one < AfterSpaces(rules.Length - 1)) || Array.IndexOf(prefix, Indent) is >= 0 and var at && at != prefix.Length - 1)
				throw new ArgumentException("A prefix is a rule, indent, or a choice of rules with indent as its last alternative.");

			if (prefix.Length > 1 && prefix.Contains(Indent))
			{
				// The same choice for a container whose indent has no width: it asks nothing of a line there.
				widthless.Add(all.Count);
				all.Add([.. prefix.Select(static one => one == Indent ? Nothing : one)]);
			}
			else
			{
				widthless.Add(-1);
			}
		}

		while (widthless.Count < all.Count)
			widthless.Add(-1);

		_prefixes   = [.. all];
		_rules      = rules;
		_alone      = [.. all.Select(static prefix => prefix.Length == 1 && prefix[0] == Indent)];
		_indents    = [.. all.Select(static prefix => prefix.Contains(Indent))];
		_spaced     = [.. all.Select(static prefix => prefix.Any(static one => one == Indent || one <= AfterSpaces(0)))];
		_widthless  = [.. widthless];
		_where      = [.. all.Select(static _ => new int[16])];
		_whereCount = new int[all.Count];
		_nothing    = new bool[all.Count];
		_askedAt    = [.. rules.Select(static _ => -1)];
		_answer     = new int[rules.Length];

		return this;
	}

	/// <summary>
	/// The grammar has trivia where it says <c>newline</c>: a line that trivia reads whole does not count.
	/// </summary>
	/// <param name="trivial">From a position to where the line ends, where trivia reads all that stands between; -1 where it does not.</param>
	public Layout Skipping(Func<int, int> trivial)
	{
		_trivial = trivial;

		return this;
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

	/// <summary>A construct that may open a container begins: remembers how many are open.</summary>
	/// <param name="at">Where the construct begins.</param>
	public bool Enter(int at)
	{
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
		if (_markCount == 0)
			throw new InvalidOperationException("A construct was left that was not entered.");

		Close(_marks[--_markCount]);

		return true;
	}

	/// <summary>The construct failed: its container is closed, and the failure stands.</summary>
	/// <remarks>
	/// Asked wherever the construct fails, also where it was never entered: a reader that can tell from
	/// the next character that the construct does not begin here does not ask <see cref="Enter"/> at all,
	/// and still comes by here. A construct is told from the ones around it by where it began, which
	/// differs from theirs because each reads its opening before the next one inside it begins. Both are
	/// the emulation's: the construct itself would open and close in its own code.
	/// </remarks>
	/// <param name="at">Where the construct began.</param>
	public bool Abort(int at)
	{
		if (_markCount > 0 && _markAt[_markCount - 1] == at)
			Close(_marks[--_markCount]);

		return false;
	}

	void Close(int depth)
	{
		while (_depth > depth)
			_whereCount[_prefix[--_depth]]--;
	}

	/// <summary>
	/// <c>Body within Prefix</c>, where the body begins: every later line begins with the prefix.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>indent</c> in the prefix is as many columns of white space as lie between where the line began, for
	/// the text around, and where the body begins; a blank line passes it. Where that is no column at all,
	/// <c>indent</c> asks nothing of any line: a prefix that is <c>indent</c> alone opens no container then,
	/// and the body's text is the text around it.
	/// </para>
	/// <para>
	/// What a blank line is left with has two answers among the reference implementations of CommonMark, and
	/// both are prefixes one can write. <c>within indent</c> reads its width of the line's white space where
	/// there is that much (cmark's list items, and every implementation's indented code);
	/// <c>within (Blank | indent)</c> reads all of it (commonmark.js's list items).
	/// </para>
	/// </remarks>
	/// <param name="position">Where the body begins.</param>
	/// <param name="prefix">Which of the grammar's prefixes.</param>
	public bool OpenAt(int position, int prefix = 0)
	{
		var start = ContentStart(position, out var lazy);
		var width = _indents[prefix] ? position - start : 0;

		if (lazy)
			OpenedOnLazyLine++;

		if (_indents[prefix] && width == 0 && !Plain)
		{
			if (_alone[prefix])
			{
				Unopened++;

				return true;
			}

			prefix = _widthless[prefix];
		}

		if (_depth == _width.Length)
		{
			var size = _depth * 2;

			Array.Resize(ref _prefix, size);
			Array.Resize(ref _width, size);
			Array.Resize(ref _summed, size);
			Array.Resize(ref _opened, size);
			Array.Resize(ref _stepIndex, size + 1);
			Array.Resize(ref _stepAt, size + 1);
		}

		// What was kept about a line was worked out for the containers below this one.
		if (_valid > _depth)
			_valid = _depth;

		_prefix[_depth] = prefix;
		_width[_depth]  = width;
		_summed[_depth] = (_depth > 0 ? _summed[_depth - 1] : 0) + (_alone[prefix] ? width : 0);
		_opened[_depth] = position;

		if (_whereCount[prefix] == _where[prefix].Length)
			Array.Resize(ref _where[prefix], _whereCount[prefix] * 2);

		_where[prefix][_whereCount[prefix]++] = _depth;

		_depth++;
		Opened++;

		if (_depth > Deepest)
			Deepest = _depth;

		return true;
	}

	/// <summary>Where the line a position is on begins for the innermost open container, and whether <c>lazyline</c> came to that line.</summary>
	int ContentStart(int position, out bool lazy)
	{
		var start = LineStart(position);

		lazy = false;

		if (_depth == 0)
			return start;

		// Opened on this line: its body began here.
		if (_opened[_depth - 1] >= start)
			return _opened[_depth - 1];

		// Entered by a line break: after the prefixes that were read there.
		Prefixes(start);

		lazy = _matched < _depth;

		return After(Math.Min(_matched, _depth));
	}

	// ---- the step to the next line ------------------------------------------------------------------

	/// <summary>
	/// <c>newline</c>: a line break and, after it, the prefix of every open container, outermost first. It
	/// fails where a prefix is not there, and where nothing follows the line break.
	/// </summary>
	/// <remarks>
	/// Where the rule that says it has trivia, the lines trivia reads whole are passed first: blank lines
	/// and lines of comment alone need no prefix, end no container and are no line to step to. And nothing
	/// is read after the prefixes: what stands there, white space included, is the next operand's.
	/// </remarks>
	public bool NewLine(ref int position)
	{
		var length = Break(position);

		if (length == 0)
			return false;

		if (_depth == 0 && _trivial is null)
		{
			if (position + length >= _length)
				return false;

			position += length;

			return true;
		}

		Line(position);

		if (_none || _matched < _depth)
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

		if (length == 0 || _depth == 0)
			return false;

		Line(position);

		if (_none || _matched >= _depth)
			return false;

		position = After(_matched);

		return true;
	}

	/// <summary>
	/// Where a whole parse of a rule that reads lines begins: the lines that do not count are passed, and
	/// nothing is read of the first that does.
	/// </summary>
	public bool Start(ref int position)
	{
		position = Counting(position);

		return true;
	}

	/// <summary>
	/// Where such a parse ends: the rest of the last line where trivia reads all of it, the lines after it
	/// that do not count, and a last line break.
	/// </summary>
	public bool Finish(ref int position)
	{
		if (_trivial is null)
			return true;

		Trivial++;

		var end = _trivial(position);

		if (end < 0)
			return true;

		position = end;

		var length = Break(end);

		// A line that counts follows: this is not the end, and the line break is left for whoever says so.
		if (length > 0 && Counting(end + length) >= _length)
			position = _length;

		return true;
	}

	/// <summary>The beginning of the first line that counts, from the beginning of a line: the lines trivia reads whole are passed.</summary>
	int Counting(int start)
	{
		while (_trivial is not null && start < _length)
		{
			Trivial++;

			var end = _trivial(start);

			if (end < 0)
				break;

			start = end + Break(end);
		}

		return start;
	}

	/// <summary>Works out what the line a line break leads to answers for the open containers.</summary>
	void Line(int at)
	{
		// Which line it leads to is a matter of the text alone, and is asked once of a line break however many containers end at it.
		if (Plain || _skipFrom != at)
		{
			_skipTo   = Counting(at + Break(at));
			_skipFrom = at;
		}

		Prefixes(_skipTo);
	}

	/// <summary>Where the line asked about last stood after a number of prefixes.</summary>
	int After(int prefixes)
	{
		if (_blankFrom >= 0 && prefixes > _blankFrom && prefixes < _blankTo)
			return Blank(prefixes);

		// The last place written down at or before that many prefixes: the ones between read nothing.
		int low = 0, high = _steps - 1;

		while (low < high)
		{
			var middle = (low + high + 1) >> 1;

			if (_stepIndex[middle] <= prefixes)
				low = middle;
			else
				high = middle - 1;
		}

		return _stepAt[low];
	}

	void Step(int prefixes, int position)
	{
		if (_steps > 0 && _stepIndex[_steps - 1] == prefixes)
		{
			_stepAt[_steps - 1] = position;

			return;
		}

		_stepIndex[_steps] = prefixes;
		_stepAt[_steps++]  = position;
	}

	/// <summary>Where a blank line stands after the <c>indent</c> containers of its row up to a number of prefixes.</summary>
	int Blank(int prefixes)
	{
		var asked = _summed[prefixes - 1] - (_blankFrom > 0 ? _summed[_blankFrom - 1] : 0);

		return (int)Math.Min(_blankAt + asked, _blankEnd);
	}

	/// <summary>What a rule answers at a place: asked once there, however many containers ask.</summary>
	int Asked(int rule, int position)
	{
		if (!Plain && _askedAt[rule] == position)
			return _answer[rule];

		Asks++;

		_askedAt[rule] = position;

		return _answer[rule] = _rules[rule](position);
	}

	/// <summary>Works out what the line that begins at a position answers for the open containers, unless it is what was kept.</summary>
	void Prefixes(int start)
	{
		if (!Plain && _line == start && _depth <= _valid && _depth <= _computed)
		{
			Kept++;

			return;
		}

		Lines++;

		_line      = start;
		_computed  = _depth;
		_valid     = _depth;
		_blankFrom = -1;
		_steps     = 0;
		_none      = start >= _length;
		_matched   = 0;

		Step(0, start);

		if (_none)
			return;

		var position = start;
		var spaces   = -1;        // where the white space at `position` ends, once looked for
		var index    = 0;

		while (index < _depth)
		{
			var prefix = _prefix[index];

			// What is known to read nothing is known for the place the line stands at.
			if (_nothingAt != position)
			{
				Array.Clear(_nothing);

				_nothingAt = position;
			}

			if (_nothing[prefix])
			{
				// It read nothing here whatever the width: so for every container that has it. On to the first of a prefix not known to.
				index = Next(index + 1, _nothing);

				Skipped++;

				continue;
			}

			// Where the run of spaces the line stands in ends: looked for once, and good for every place inside the run.
			if (spaces < position && _spaced[prefix])
			{
				spaces = position;

				while (spaces < _length && Text[spaces] == ' ')
					spaces++;

				Read += spaces - position;
			}

			if (_alone[prefix])
			{
				if (EndsLine(spaces) && !Plain)
				{
					if (spaces == position)
					{
						// Nothing is left of a blank line: indent reads nothing, whatever its width.
						_nothing[prefix] = true;

						continue;
					}

					if (_blankFrom < 0)
					{
						// A blank line passes every container of indent alone in a row, each reading its width of what is left.
						var stop = Next(index, _alone);

						_blankFrom = index;
						_blankTo   = stop;
						_blankAt   = position;
						_blankEnd  = spaces;

						position = Blank(stop);
						index    = stop;

						Step(index, position);

						Passed++;

						continue;
					}
				}

				Tries++;

				if (EndsLine(spaces))
				{
					position = Math.Min(position + _width[index], spaces);

					Step(++index, position);

					continue;
				}

				if (spaces - position < _width[index])
					break;

				position += _width[index];

				Step(++index, position);

				continue;
			}

			// A choice: its alternatives in order.
			var end      = -1;
			var whatever = true;        // the answer does not depend on the container's width
			var byRule   = false;       // what was read was read by a rule, past what the run of spaces told

			Tries++;

			foreach (var alternative in _prefixes[prefix])
			{
				if (alternative == Nothing)
				{
					end = position;

					break;
				}

				if (alternative <= AfterSpaces(0))
				{
					// The run of spaces, whose end is known, and the rule from there: one answer for the whole run.
					end = Asked(AfterSpaces(0) - alternative, spaces);

					if (end >= 0)
						break;

					continue;
				}

				if (alternative != Indent)
				{
					end = Asked(alternative, position);

					if (end >= 0)
					{
						byRule = true;

						break;
					}

					continue;
				}

				if (EndsLine(spaces))
				{
					// A blank line passes; with nothing left of it, whatever the width.
					end      = Math.Min(position + _width[index], spaces);
					whatever = spaces == position;

					break;
				}

				// Its width of white space, or the prefix is not there.
				whatever = false;

				if (spaces - position >= _width[index])
					end = position + _width[index];
			}

			if (end < 0)
				break;

			index++;

			if (end == position)
			{
				if (whatever && !Plain)
					_nothing[prefix] = true;

				continue;
			}

			if (byRule)
				Read += end - position;

			position = end;

			Step(index, position);
		}

		_matched = index;
	}

	/// <summary>The first container at or after an index whose prefix is not one of those flagged, or the number of containers.</summary>
	int Next(int index, bool[] flagged)
	{
		var next = _depth;

		for (var prefix = 0; prefix < flagged.Length; prefix++)
		{
			if (flagged[prefix])
				continue;

			var where = _where[prefix];

			int low = 0, high = _whereCount[prefix];

			while (low < high)
			{
				var middle = (low + high) >> 1;

				if (where[middle] < index)
					low = middle + 1;
				else
					high = middle;
			}

			if (low < _whereCount[prefix] && where[low] < next)
				next = where[low];
		}

		return next;
	}
}
