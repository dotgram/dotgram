using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Where the rules that measure a token ended, remembered for the source they read
/// (<see cref="GramCompilerOptions.RememberExtents"/>).
/// </summary>
/// <remarks>
/// <para>
/// A token whose rest a rule reads is measured by the engine, and a rule that reads a token inside
/// itself — a string in the hole of an interpolated one — measures that one on the way. The host then
/// reads the hole as a text of its own: it is tokenized over a window of the same source, the inner
/// token is measured again from its first character, and the one inside that again. A nest of
/// <c>n</c> tokens is measured <c>n</c> times over, each time to the end of what is left.
/// </para>
/// <para>
/// So the engine writes down where each such rule first ended, at every call of it and not only at
/// the one the lexer asked for, in a store kept for the source. A measurement that finds its rule and
/// place there answers without reading, and a call of the rule whose value nothing reads steps over
/// the text the same way.
/// </para>
/// <para>
/// What makes an answer one for another window is how far the reading looked. A window is a prefix
/// of the source, so a reading that saw nothing at or past the window's end saw in the longer text
/// exactly what it would see in the window. The engine keeps the furthest place a reading stood at
/// (<c>high</c>), and an answer is used only in a window that reaches at least that far and no
/// further than the text it was read in.
/// </para>
/// <para>
/// A call stepped over leaves no way back into the rule, and the rule may have had one. So the step
/// leaves a way back of its own: taken, it calls the rule as it would have been called and refuses
/// the first ending it comes to — the one already tried — which is where the reading would have been
/// had the rule been read the first time.
/// </para>
/// </remarks>
sealed partial class Machine
{
	List<RuleSymbol>? _extentRules;

	/// <summary>
	/// The rules whose endings are remembered: those the lexer measures the rest of a terminal by, and
	/// those that reach one of them and are called where nothing reads their value — a token that holds
	/// another, read inside a third. Only where the engine builds a value for the rule, which is what an
	/// entry of the arena tells its rule by; and none at all where no rule that measures a token is read
	/// inside one that does: only a token inside a token is measured again, and an ending is written down
	/// only there.
	/// </summary>
	IReadOnlyList<RuleSymbol> ExtentRules
	{
		get
		{
			if (_extentRules is null)
			{
				var measuring = new HashSet<RuleSymbol>(_settings.ExtentRules ?? []);
				var reaching  = new Dictionary<RuleSymbol, bool>();
				var called    = new HashSet<RuleSymbol>();

				// A rule handed something by its call ends where what it is handed lets it, which a rule and a place do not say.
				foreach (var node in Unread)
					if (node is Node.Call(var rule, { Count: 0 }))
						called.Add(rule);

				_extentRules = [];

				foreach (var rule in _rules)
					if (ValueRule(rule) >= 0 && !_graph.Climbing.ContainsKey(rule) && !Reentrant.ContainsKey(rule) &&
						(measuring.Contains(rule) || called.Contains(rule) && Reaches(rule)))
					{
						_extentRules.Add(rule);
					}

				if (!Nested())
					_extentRules.Clear();

				// Whether a rule that measures a token is read inside one that does: a token inside a token.
				bool Nested()
				{
					var entered = new HashSet<RuleSymbol>();
					var pending = new Stack<RuleSymbol>(_extentRules.Where(measuring.Contains));

					while (pending.Count > 0)
					{
						if (!_graph.Bodies.TryGetValue(pending.Pop(), out var body))
							continue;

						foreach (var node in NodeWalk.Descendants(body))
						{
							if (node is not Node.Call(var inner, _))
								continue;

							if (measuring.Contains(inner) && _extentRules.Contains(inner))
								return true;

							if (entered.Add(inner))
								pending.Push(inner);
						}
					}

					return false;
				}

				bool Reaches(RuleSymbol rule)
				{
					if (measuring.Contains(rule))
						return true;

					if (reaching.TryGetValue(rule, out var known))
						return known;

					reaching[rule] = false;

					var reaches = false;

					if (_graph.Bodies.TryGetValue(rule, out var body))
						foreach (var node in NodeWalk.Descendants(body))
							if (node is Node.Call(var inner, _) && Reaches(inner))
							{
								reaches = true;

								break;
							}

					return reaching[rule] = reaches;
				}
			}

			return _extentRules;
		}
	}

	/// <summary>
	/// Whether this machine's engine remembers where its measuring rules ended: asked for, with a source
	/// to keep the answers by and a quiet reading to tell from one whose refusal is read. Not where a rule's
	/// ending depends on more than the rule, the place and the text: a context, which of the grammar's
	/// readings is being made, or a hook that is handed the reader's own state.
	/// </summary>
	internal bool RemembersExtents => _settings.RemembersExtents && Tracing is null && Quiets && UsesInput &&
		!UsesContext && !UsesReading && !ReadsState && !BufferedInput && !OverKinds && ExtentRules.Count > 0;

	/// <summary>Whether an answer found is read again and held to the reading.</summary>
	bool ChecksExtents => RemembersExtents && _settings.ChecksRemembered;

	/// <summary>The store's class.</summary>
	string ExtentStore => Tag.Named("Extents");

	/// <summary>A measuring rule's number in the tests of an entry's rule.</summary>
	string ExtentIndexes => string.Join(" or ", ExtentRules.Select(rule => ValueRule(rule).ToString(CultureInfo.InvariantCulture)));

	/// <summary>
	/// The engine's own: how far the reading stood, and the store of the source where the reading is quiet and
	/// the source has one. A source gets its store with the first ending written, so a text with no token inside
	/// a token never has one.
	/// </summary>
	void ExtentLocals(Writer file)
	{
		if (!RemembersExtents)
			return;

		file.Line("var high = pos;");
		file.Line("var remembers = failure.Quiet;");
		file.Line($"var extents = remembers ? {ExtentStore}.Find(parserInput) : null;");
	}

	/// <summary>Keeps how far the reading stood, where it is about to stand somewhere else.</summary>
	void ExtentStood(Writer writer)
	{
		if (RemembersExtents && !_lowering)
			writer.Line("if (p > high) high = p;");
	}

	/// <summary>
	/// A look one character decided, which found the character it asked for and did not step over it: the
	/// reading saw it all the same, and a text that ends before it would have answered the look otherwise.
	/// </summary>
	void ExtentLooked(Writer writer)
	{
		if (RemembersExtents && !_lowering)
			writer.Line("if (p + 1 > high) high = p + 1;");
	}

	/// <summary>
	/// A reading that asked the host, which may have looked anywhere in the text it was handed and at
	/// nothing else: what the reading ends is an answer for a text of the same length alone.
	/// </summary>
	void ExtentUnknown(Writer writer)
	{
		if (RemembersExtents && !_lowering)
			writer.Line("high = text.Length;");
	}

	/// <summary>
	/// Before a scan whose rule looks: a look inside a scanner leaves no trace in where the scan ends, so the
	/// reading is taken to have seen as far as the rule can see from here — a count of characters where the
	/// rule has one, and the whole text where it has none.
	/// </summary>
	void ExtentScanAhead(Writer writer, RuleSymbol rule)
	{
		if (!RemembersExtents || _lowering || !Looks(rule, []))
			return;

		writer.Line(Sight(new Node.Call(rule, []), []) is { } sight
			? $"if (p + {sight.ToString(CultureInfo.InvariantCulture)} > high) high = p + {sight.ToString(CultureInfo.InvariantCulture)} < text.Length ? p + {sight.ToString(CultureInfo.InvariantCulture)} : text.Length;"
			: "high = text.Length;");
	}

	/// <summary>Whether a rule read by a scanner holds a look, a test of the end among them, or asks the host.</summary>
	bool Looks(RuleSymbol rule, HashSet<RuleSymbol> entered)
	{
		if (!entered.Add(rule) || !_graph.Bodies.TryGetValue(rule, out var body))
			return false;

		foreach (var node in NodeWalk.Descendants(body))
			if (node is Node.Lookahead or Node.External || node is Node.Call(var called, _) && Looks(called, entered))
				return true;

		return false;
	}

	/// <summary>
	/// How many characters from where it begins a node can see at most, or null where there is no such count:
	/// a repetition without a bound, a rule that comes back to itself, anything the host is asked.
	/// </summary>
	int? Sight(Node node, HashSet<RuleSymbol> entered)
	{
		switch (node)
		{
			case Node.Empty or Node.Guard or Node.Condition or Node.Reading or Node.Glue or Node.Behind:
				return 0;

			case Node.Element:
				return 1;

			case Node.Literal(var text):
				return text.Length;

			case Node.Sequence(var nodes):
			{
				var sum = 0;

				foreach (var one in nodes)
				{
					if (Sight(one, entered) is not { } part)
						return null;

					sum += part;
				}

				return sum;
			}

			case Node.Choice(var nodes):
			{
				var most = 0;

				foreach (var one in nodes)
				{
					if (Sight(one, entered) is not { } part)
						return null;

					most = Math.Max(most, part);
				}

				return most;
			}

			case Node.Repeat(var body, _, var max):
				return max is { } turns && Sight(body, entered) is { } turn && (long)turns * turn < 4096 ? turns * turn : null;

			case Node.Atomic(var body):
				return Sight(body, entered);

			case Node.Marked(var body, _):
				return Sight(body, entered);

			case Node.Lookahead(_, var body):
				return Sight(body, entered);

			case Node.Capture(_, var body):
				return Sight(body, entered);

			case Node.Construct(var body, _):
				return Sight(body, entered);

			case Node.Call(var rule, { Count: 0 }):
			{
				if (!entered.Add(rule) || !_graph.Bodies.TryGetValue(rule, out var body))
					return null;

				var sight = Sight(body, entered);

				entered.Remove(rule);

				return sight;
			}

			default:
				return null;
		}
	}

	/// <summary>A scan that says how far it read, which is how far the reading looked.</summary>
	void ExtentScanned(Writer writer)
	{
		if (RemembersExtents && !_lowering)
			writer.Line("if (scanReached > high) high = scanReached;");
	}

	/// <summary>
	/// Written at <c>Return:</c>: a measuring rule's first ending is an answer. The entry still says a call
	/// the first time its rule ends, and a completed one every time after, which is what tells the first.
	/// Only of a rule read inside the one the reading began with: that is the token inside a token, which is
	/// what is measured again. The outermost one's ending would be asked for only by a second reading of the
	/// same window, and writing it down would cost every plain token a record nothing reads.
	/// </summary>
	void ExtentReturned(Writer file)
	{
		if (!RemembersExtents)
			return;

		file.Line("if (p > high) high = p;");
		file.Line(
			$"if (remembers && call != 0 && returned.Kind == ParserEntry.Call && returned.RuleIndex is {ExtentIndexes}) " +
			$"(extents ??= {ExtentStore}.Of(parserInput)).Write(returned.RuleIndex, returned.Position, p, high, text.Length);");
	}

	HashSet<Node>? _unread;

	/// <summary>The calls nothing reads the value of: those of a rule that builds none, under no capture, binding or look.</summary>
	HashSet<Node> Unread
	{
		get
		{
			if (_unread is null)
			{
				_unread = new HashSet<Node>(NodeIdentity.Instance);

				foreach (var rule in _rules)
					if (_graph.Bodies.TryGetValue(rule, out var body) && ValueRule(rule) < 0 && !_graph.BuildsValue(rule) &&
						ReferenceEquals(_graph.ValueOwner(rule), rule))
					{
						Collect(body);
					}
			}

			return _unread;

			void Collect(Node node)
			{
				if (node is Node.Capture or Node.Bind or Node.Lookahead or Node.Construct)
					return;

				if (node is Node.Call)
					_unread.Add(node);

				foreach (var child in node.Children)
					Collect(child);
			}
		}
	}

	/// <summary>Whether a call of <paramref name="rule"/> may be stepped over where its ending is remembered.</summary>
	bool ExtentSite(Node node, RuleSymbol rule, int saying, bool seams)
	{
		return RemembersExtents && !_lowering && saying < 0 && !seams && _doorLooking == 0 &&
			node is Node.Call(_, { Count: 0 }) && ExtentRules.Contains(rule) && Unread.Contains(node);
	}

	/// <summary>
	/// The question at a call nothing reads the value of: is the rule's ending here remembered, for a window
	/// like this one. Where it is the reading steps to it, leaving a way back that reads the rule after all.
	/// </summary>
	/// <param name="writer">The call's state, before the call is written.</param>
	/// <param name="node">The call.</param>
	/// <param name="rule">The rule called.</param>
	/// <param name="next">Where the reading goes on.</param>
	void ExtentAsked(Writer writer, Node node, RuleSymbol rule, int next)
	{
		_usesCompleted = true;

		var again  = Reserve(out var atAgain);
		var back   = Reserve(out var atBack);
		var index  = ValueRule(rule).ToString(CultureInfo.InvariantCulture);
		var power  = _graph.Climbing.Count > 0 ? ", power" : "";

		writer.Line($"if (extents != null && extents.Read({index}, p, text.Length, out var extentEnd, out var extentHigh))");

		using (writer.Block(""))
		{
			if (ChecksExtents)
			{
				writer.Line($"var extentCheck = new {CSharpEmitter.FailureType}();");
				writer.Line(
					$"if ({Tag.Named("Recognize")}(text, p, {Resuming(writer, _entries[rule])}, {index}{(_graph.Climbing.Count > 0 ? ", 0" : "")}, " +
					$"false, false{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, ref extentCheck, out _) != extentEnd) {ExtentStore}.Broken++;");
			}

			writer.Line(
				$"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(writer, again)}, p, call, atomic, repeat, lookahead, 0{KeptPower}));");
			writer.Line("if (extentHigh > high) high = extentHigh;");
			writer.Line("p = extentEnd;");
			writer.Line($"goto {Label(writer, next)};");
		}

		// The way back: the call as it would have been made, coming back to where its first ending is refused.
		CountStep(atAgain);
		atAgain.Line("var callIndex = entries.Count;");
		atAgain.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Call, {Resuming(atAgain, back)}, p, call, atomic, repeat, lookahead, " +
			$"{LexemeCalled(node, rule).ToString(CultureInfo.InvariantCulture)}, {EngineRuleIndex(rule)}{power}));");
		atAgain.Line("call = callIndex;");

		if (_graph.Climbing.Count > 0)
			atAgain.Line("power = 0;");

		atAgain.Line($"goto {Label(atAgain, _entries[rule])};");

		// The first ending is the one the step took, and what followed it has been refused already. Any other
		// ending of this call goes on from the call as it stands in the grammar.
		atBack.Line("#if DOTGRAM_COUNTS");
		atBack.Line($"{ExtentStore}.ExtentsBack++;");
		atBack.Line("#endif");
		atBack.Line("var done = entries[completedCall];");
		atBack.Line(
			$"entries[completedCall] = new ParserEntry(done.Kind, {Resuming(atBack, next)}, done.Position, done.CallIndex, done.AtomicIndex, " +
			$"done.RepeatIndex, done.LookaheadIndex, done.Value, done.RuleIndex{(_graph.Climbing.Count > 0 ? ", done.Power" : "")});");
		atBack.Line("expected = null;");
		atBack.Line($"goto {Label(atBack, Fail)};");
	}

	/// <summary>
	/// The question at a wrapper that only measures: the same, of the rule the lexer asked for. A quiet
	/// reading alone, since one whose refusal is read has to be made.
	/// </summary>
	void ExtentMeasured(Writer file, RuleSymbol root, string engine, string entry, string enginePower)
	{
		if (!RemembersExtents || !ExtentRules.Contains(root))
			return;

		var index = ValueRule(root).ToString(CultureInfo.InvariantCulture);

		file.Line($"if (failure.Quiet && {ExtentStore}.Find(parserInput) is {{ }} extents && extents.Read({index}, pos, text.Length, out var extentEnd, out _))");

		using (file.Block(""))
		{
			if (ChecksExtents)
			{
				file.Line($"var extentCheck = new {CSharpEmitter.FailureType}();");
				file.Line(
					$"if ({engine}(text, pos, {entry}, {index}{enginePower}, false, false{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, " +
					$"ref extentCheck, out _) != extentEnd) {ExtentStore}.Broken++;");
			}

			file.Line("value = default!;");
			file.Line("return extentEnd;");
		}

		file.Line();
	}

	/// <summary>The store, written beside the engine that fills it.</summary>
	internal string RenderExtents()
	{
		if (!RemembersExtents)
			return "";

		var file = new Writer(1);

		file.Line("/// <summary>Where the rules that measure a token first ended in one source, each with how far its reading stood and the length of the text it read.</summary>");

		using (file.Block($"sealed class {ExtentStore}"))
		{
			file.Line($"[global::System.ThreadStatic] static {ExtentStore}? last;");
			file.Line();
			file.Line("readonly global::System.WeakReference<string> source;");
			file.Line("readonly global::System.Collections.Generic.Dictionary<long, (int End, int High, int Length)> ends = new global::System.Collections.Generic.Dictionary<long, (int End, int High, int Length)>();");
			file.Line("readonly int room;");
			file.Line();

			if (ChecksExtents)
			{
				file.Line("/// <summary>The endings found that the rule read again did not end at.</summary>");
				file.Line("internal static long Broken;");
				file.Line();
			}

			file.Line("#if DOTGRAM_COUNTS");
			file.Line("internal static long ExtentsAsked, ExtentsFound, ExtentsWritten, ExtentsBack;");
			file.Line("#endif");
			file.Line();

			using (file.Block($"{ExtentStore}(string input)"))
			{
				file.Line("source = new global::System.WeakReference<string>(input);");
				// A remembered rule begins past the characters that open its token, so a source has fewer of them than characters.
				file.Line("room   = 64 + input.Length / 2;");
			}

			file.Line();
			file.Line("/// <summary>The store of <paramref name=\"input\"/> where it is the one this thread wrote to last, or null.</summary>");

			using (file.Block($"internal static {ExtentStore}? Find(string input)"))
			{
				file.Line("var extents = last;");
				file.Line();
				file.Line("return extents != null && extents.source.TryGetTarget(out var known) && global::System.Object.ReferenceEquals(known, input) ? extents : null;");
			}

			file.Line();
			file.Line("/// <summary>The store of <paramref name=\"input\"/>: the one this thread wrote to last, or a new one.</summary>");

			using (file.Block($"internal static {ExtentStore} Of(string input)"))
			{
				file.Line("var extents = last;");
				file.Line();
				file.Line("if (extents == null || !extents.source.TryGetTarget(out var known) || !global::System.Object.ReferenceEquals(known, input))");
				file.Then($"last = extents = new {ExtentStore}(input);");
				file.Line();
				file.Line("return extents;");
			}

			file.Line();
			file.Line("/// <summary>Whether <paramref name=\"rule\"/> read at <paramref name=\"at\"/> ends the same in a text of <paramref name=\"length\"/>: it stood no further, and read a text no shorter.</summary>");

			using (file.Block("internal bool Read(int rule, int at, int length, out int end, out int high)"))
			{
				file.Line("#if DOTGRAM_COUNTS");
				file.Line("ExtentsAsked++;");
				file.Line("#endif");

				using (file.Block("if (ends.TryGetValue((long)rule << 32 | (uint)at, out var one) && one.High <= length && length <= one.Length)"))
				{
					file.Line("#if DOTGRAM_COUNTS");
					file.Line("ExtentsFound++;");
					file.Line("#endif");
					file.Line("end  = one.End;");
					file.Line("high = one.High;");
					file.Line();
					file.Line("return true;");
				}

				file.Line();
				file.Line("end  = 0;");
				file.Line("high = 0;");
				file.Line();
				file.Line("return false;");
			}

			file.Line();
			file.Line("/// <summary>A first ending read: kept unless one that serves more windows is, and while there is room.</summary>");

			using (file.Block("internal void Write(int rule, int at, int end, int high, int length)"))
			{
				file.Line("var key = (long)rule << 32 | (uint)at;");
				file.Line();

				using (file.Block("if (ends.TryGetValue(key, out var one))"))
				{
					file.Line("if (one.Length > length || one.Length == length && one.High <= high)");
					file.Then("return;");
				}

				file.Line("else if (ends.Count >= room)");
				file.Then("return;");
				file.Line();
				file.Line("#if DOTGRAM_COUNTS");
				file.Line("ExtentsWritten++;");
				file.Line("#endif");
				file.Line("ends[key] = (end, high, length);");
			}
		}

		return file.ToString();
	}
}
