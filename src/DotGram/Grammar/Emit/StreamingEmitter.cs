using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Reading through a window: the overloads of §6.3, and what decides a grammar gets them.
/// </summary>
/// <remarks>
/// <para>
/// The parse over a string is one machine over one span. This is the other half — the
/// same grammar read a part at a time, with everything that follows from the input not
/// being all there: a result that ran into the end of the window is not an answer yet,
/// a record is handed over as it is read and cannot be taken back, and the parts are run
/// in order rather than compiled into one machine.
/// </para>
/// <para>
/// Kept together because they answer one question between them — what may be streamed,
/// and how — and because the two paths must agree about a grammar or the same input
/// reads two ways. The tests that hold them to that give one feed both doors and compare.
/// </para>
/// </remarks>
static partial class CSharpEmitter
{
	/// <summary>
	/// What the driver of a streamed <c>parse</c> reads: the stages of the rule in turn, the
	/// recognizer of each part, and what it does about a bad element (<see cref="EmitStreamingParse"/>).
	/// </summary>
	sealed record StreamedParse
	{
		/// <summary>The stages of the rule, in the order they are read.</summary>
		public required IReadOnlyList<Stage> Stages { get; init; }

		/// <summary>The recognizer of each stage that is not a call, by its index; empty for one that is.</summary>
		public required IReadOnlyList<string> Parts { get; init; }

		/// <summary>The recognizer of the trivia between the stages, where the rule has any.</summary>
		public string? Trivia { get; init; }

		/// <summary>What the repetition was told to do about a bad element, where it was told.</summary>
		public Recovery? Recovery { get; init; }

		/// <summary>The recognizer of where the parse may pick up again, where it recovers.</summary>
		public string? Sync { get; init; }

		/// <summary>The method that builds what stands for a bad element.</summary>
		public required string Factory { get; init; }

		/// <summary>The probe that asks whether a stage's rest stands next, by the stage's index; null for none.</summary>
		public required Func<int, string?> Continuation { get; init; }

		/// <summary>Whether a recognizer the stages call takes the whole input.</summary>
		public bool Input { get; init; }

		/// <summary>The recognizer of a stage's rule.</summary>
		public required Func<RuleSymbol, string> Recognize { get; init; }

		/// <summary>The grammar's context as the parts take it, or nothing.</summary>
		public string Takes { get; init; } = "";

		/// <summary>Whether a rule's recognizer asks whether the reading locates.</summary>
		public bool Locates { get; init; }

		/// <summary>
		/// Whether a reader of the grammar probes the stack, so that the failures the parts are read with carry
		/// the limits of the call (<c>Failure.Limits</c>).
		/// </summary>
		public bool Probes { get; init; }

		/// <summary>Whether the failures the parts are read with carry the sets that tied (<c>Failure.ExpectedMore</c>).</summary>
		public bool Ties { get; init; }

		/// <summary>
		/// What a stage's rule is said by where it was wanted and read nothing, as a call of it is said
		/// over a string (docs/syntax.md §7.5): the C# of the set, or null where it is said by what it wanted.
		/// </summary>
		public Func<RuleSymbol, string?> Named { get; init; } = static _ => null;
	}

	/// <summary>A generated comment's link to what the specification says of the input forms, §6.3.</summary>
	static readonly string Section63 = $"<see href=\"{PublicDocs.Link("syntax.md", "63-the-input-type-picks-the-execution-mode")}\">docs/syntax.md §6.3</see>";

	/// <summary>The same of a repetition that recovers, §8.2.</summary>
	static readonly string Section82 = $"<see href=\"{PublicDocs.Link("syntax.md", "82-recover--a-repetition-that-survives-a-bad-element")}\">docs/syntax.md §8.2</see>";

	/// <summary>
	/// <c>find</c> over a reader: the same occurrences, out of input that is never all
	/// there at once.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The same loop as the one over a string, with one thing added: a result that ran
	/// into the end of the window is not an answer yet. The input could have carried it
	/// further — <c>['0'..'9']+</c> stopped at a buffer boundary is two occurrences where
	/// there is one — and a failure that reached the end could have matched. So anything
	/// that touches the end is provisional while the reader has more, and the window is
	/// read into and the question asked again from the same place.
	/// </para>
	/// <para>
	/// That is also what keeps <c>eof</c> honest: the end of a full buffer looks exactly
	/// like the end of the input to a recognizer, and the only thing that can tell them
	/// apart is whether the reader is finished.
	/// </para>
	/// </remarks>
	/// <param name="text">
	/// The publication's names and arguments. Where the build traces, its <c>Tracing</c> is what it
	/// numbers events by: each start is then a reading told to the sink set where the call is made,
	/// its positions counted from the beginning of the input.
	/// </param>
	static void EmitStreamingFind(Writer file, ResultTypes results, PublicationText text, string hands, bool rewinds)
	{
		var (publication, method, name, match, takes, machine, built, tracing) =
			(text.Publication, text.Method, text.Name, text.Match, text.Takes, text.Machine, text.Built, text.Tracing);
		var builds = built is not null;
		var places = text.Places;
		var lines  = text.PlacesLines;

		var recognized = builds ? "recognized" : "window.Text(start, end - start)";
		var returns    = $"global::System.Collections.Generic.IEnumerable<{match}>";

		// The form that takes the limits of one call (LimitedOf), which the public one calls.
		var limited    = LimitedOf(publication, tries: false);
		var limiting   = limited is null ? "" : "ParserLimits? limits, ";
		var limits     = limited is null ? "" : "limits, ";

		file.Line($"/// <summary>Every occurrence of <c>{name}</c> in a reader, read as it is asked for.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// The input is read through a buffer that is reused, so what is held is what the");
		file.Line($"/// occurrence being read needs and not the input ({Section63}).");
		file.Line("/// </remarks>");

		// Where the build traces, the sink set where the call is made is handed to the iterator,
		// whose body runs at the first MoveNext.
		if (tracing is not null)
		{
			using (Form(file, publication, returns, method, $"global::System.IO.TextReader input{takes}", limited, reads: true))
				file.Line($"return {TracedOf(method)}({limits}input{(takes.Length > 0 ? ", context" : "")}, Tracing_DotGram.Value);");

			file.Line();
		}

		using (tracing is null
			? Form(file, publication, returns, method, $"global::System.IO.TextReader input{takes}", limited, text.Probes, lazy: true)
			: file.Block($"static {returns} {TracedOf(method)}({limiting}global::System.IO.TextReader input{takes}, GramTrace? trace)"))
		{
			file.Line($"var window = new {WindowType}(input, {WindowSize});");
			file.Line("var start  = 0;");
			file.Line();

			using (file.Block("while (true)"))
			{
				file.Line($"var failure = {WindowFailure(places, lines, text.Probes && limited is not null)};");
				Marked(file, rewinds && takes.Length > 0, "");
				file.Line();

				if (tracing is null)
					file.Line($"var end = {MethodOf(publication.Rule)}(window.Span(), start{hands});");
				else
				{
					file.Line(TraceBegin("read", name, "start", machine, "null", null, finding: true, sink: "trace", offset: "window.Offset"));
					TracedRead(file, $"{MethodOf(publication.Rule)}(window.Span(), start{hands})", built, declare: true, sink: "trace");
				}

				file.Line();

				// Reaching the end of what is held is not the same as reaching the end of the
				// input, and only the reader knows which one it was.
				using (file.Block(
					"if (((end < 0 ? failure.Position : end) >= window.Length || failure.Starved) && " +
					"!window.Ended)"))
				{
					Rewound(file, rewinds && takes.Length > 0, "");
					file.Line("window.Extend(ref start);");
					file.Line("continue;");
				}

				file.Line();

				using (file.Block("if (end < 0)"))
				{
					file.Line("if (start >= window.Length)");
					file.Then("yield break;");
					file.Line();
					file.Line("start++;");
					file.Line("continue;");
				}

				file.Line();
				file.Line(
					$"yield return {match}.Success({recognized}, window.Offset + start, end - start);");
				file.Line();
				file.Line("// A rule that matches nothing would otherwise find it for ever.");
				file.Line("start = end > start ? end : start + 1;");
				file.Line();
				file.Line("if (start > window.Length)");
				file.Then("yield break;");
			}
		}

		file.Line();

		EmitOverLines(
			file, PublishedAccess(publication), $"global::System.Collections.Generic.IEnumerable<{match}>",
			publication.Joined ? publication.MethodName : method, results.MemberOf(method), name, takes, publication.Joined,
			limited is null ? null : (limited, results.MemberOf(limited)));
	}

	/// <summary>
	/// The same method again, taking lines rather than a reader (§6.3).
	/// </summary>
	/// <remarks>
	/// One line, because a sequence of lines is a reader once the terminators are put
	/// back. Written out rather than left to the caller so that <c>File.ReadLines</c> and
	/// a <c>List&lt;string&gt;</c> are as ordinary an input as a string is.
	/// </remarks>
	/// <param name="segments">
	/// Whether the grammar names <c>eos</c>, so that the lines are its segments, each read with the
	/// end of a segment after it, and the method is the only form the publication streams in.
	/// </param>
	/// <param name="limited">
	/// What this method's form that takes the limits of one call is named (<see cref="LimitedOf"/>), and what it
	/// calls: the reader's form of that name, through the class as <paramref name="called"/> is. Null where the
	/// forms take none.
	/// </param>
	static void EmitOverLines(
		Writer file, string access, string returns, string method, string called, string name, string takes = "",
		bool segments = false, (string Name, string Called)? limited = null)
	{
		if (segments)
		{
			file.Line($"/// <summary>Reads <c>{name}</c> from a sequence of segments, as they are asked for ({Section63}).</summary>");
			file.Line("/// <remarks>");
			file.Line("/// Each segment is read with the end of a segment after it, which <c>eos</c> matches; a");
			file.Line("/// segment that holds U+0000 throws a <see cref=\"global::System.FormatException\"/> when it is reached.");
			file.Line("/// </remarks>");
		}
		else
		{
			file.Line($"/// <summary>The same, over a sequence of lines ({Section63}).</summary>");
			file.Line("/// <remarks>");
			file.Line("/// The lines are read as though they were a file, with a newline put back on the");
			file.Line($"/// end of each: a sequence of lines has had its terminators taken off, and <c>{name}</c>");
			file.Line("/// may well be looking for one.");
			file.Line("/// </remarks>");
		}

		var limits = limited is null ? "" : "limits, ";

		if (limited is { } form)
			called = form.Called;

		using (Form(file, access, returns, method, $"global::System.Collections.Generic.IEnumerable<string> input{takes}", limited?.Name, reads: true))
		{
			// Through the class: this overload's own parameters are called `input` and `context`, and a
			// publication may be named either.
			var call = $"{called}({limits}lines_DotGram{(takes.Length > 0 ? ", context" : "")})";

			if (returns.StartsWith("global::System.Collections.Generic.IEnumerable<", StringComparison.Ordinal))
			{
				// Lazy: the enumerator is taken at the first MoveNext and let go when the
				// caller's loop ends, breaks or throws. The form has checked its arguments, at the call.
				file.Line($"return OverLines_DotGram({limits}input{(takes.Length > 0 ? ", context" : "")});");
				file.Line();

				var element = returns.Substring(returns.IndexOf('<') + 1, returns.Length - returns.IndexOf('<') - 2);

				using (file.Block(
					$"static global::System.Collections.Generic.IEnumerable<{element}> OverLines_DotGram(" +
					$"{(limited is null ? "" : "ParserLimits? limits, ")}global::System.Collections.Generic.IEnumerable<string> input{takes})"))
				{
					file.Line($"using var lines_DotGram = new {LinesType}(input);");
					file.Line();
					file.Line($"foreach (var item_DotGram in {call})");
					file.Then("yield return item_DotGram;");
				}
			}
			else
			{
				file.Line($"using var lines_DotGram = new {LinesType}(input);");
				file.Line();
				file.Line($"return {call};");
			}
		}
	}

	/// <summary>
	/// Where the context is taken before a reading the window may make again: a reading that ran into
	/// the end of what the window holds is not an answer while the reader has more, and is made again
	/// once it does. Over a context with a <c>Mark()</c> and a <c>Rollback</c> (GRAM5013, §7.7) that
	/// reading begins from the context the first began from, as a string's single reading does, rather
	/// than from what the first one's guards and constructions wrote.
	/// </summary>
	static void Marked(Writer file, bool rewinds, string tag)
	{
		if (rewinds)
			file.Line($"var mark{tag} = context.Mark();");
	}

	/// <summary>Puts the context back where <see cref="Marked"/> took it, before the window grows and the reading is made again.</summary>
	static void Rewound(Writer file, bool rewinds, string tag)
	{
		if (rewinds)
			file.Line($"context.Rollback(mark{tag});");
	}

	/// <summary>
	/// Whether this publication gets a reader overload (§6.3).
	/// </summary>
	/// <remarks>
	/// <c>find</c> only, for now. It is the directive the analysis has least to prove
	/// about: an occurrence is looked for and then handed over, so the window may move at
	/// every one of them, and all that is left to ask is whether one occurrence fits in a
	/// window at all. <c>parse</c> needs the decomposition <see cref="Retention.PlanFor"/>
	/// does, because what lets it move is a committed repetition in the middle of it.
	/// </remarks>
	/// <summary>
	/// <c>parse</c> over a reader: the rule's parts, handed over as they are read.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The stages are run in order rather than compiled into one machine, and that is the
	/// whole difference from the parse over a string. A machine may backtrack anywhere
	/// inside the rule; a stream may not go back past what it has handed over. What makes
	/// the two agree is the mark: at every boundary of the marked repetition the complete
	/// continuation gets first refusal, and an element actually accepted or recovered is then
	/// committed. Any other repetition is read for as long as its element matches, which is
	/// what the string reads where the analysis let it stream, and the other stages once each.
	/// </para>
	/// <para>
	/// Each stage reads through the window with the same provisional rule <c>find</c> uses:
	/// a result that ran into the end of what is held is not an answer while the reader has
	/// more.
	/// </para>
	/// </remarks>
	/// <param name="tracing">
	/// Where the build traces, what it numbers events by: each part read is then a reading told to
	/// the sink set where the call is made, its positions counted from the beginning of the input.
	/// What is only asked — whether the trivia, the rest of the rule or the synchronization stands
	/// next — is not.
	/// </param>
	/// <param name="parse">The stages the driver reads in turn and what it reads each of them with.</param>
	static void EmitStreamingParse(
		Writer file, RecognitionGraph graph, ResultTypes results, Publication publication, TraceTables? tracing,
		StreamedParse parse)
	{
		var (stages, parts, trivia, recovery, sync, factory, continuation, input, recognize, takes, locates) =
			(parse.Stages, parse.Parts, parse.Trivia, parse.Recovery, parse.Sync, parse.Factory, parse.Continuation,
			 parse.Input, parse.Recognize, parse.Takes, parse.Locates);

		// The grammar's context, where the parts take one: handed to every part the stages read.
		var context = takes.Length > 0 ? ", context" : "";

		// Where that context can be put back (GRAM5013), a reading the window makes again once it holds
		// more begins from the context the first one began from.
		var rewinds = takes.Length > 0 && graph.ContextRewinds;

		// Where locations are decided per call, a rule's recognizer asks whether this reading locates,
		// and a reader's does not: it is the plain door's, and the located door is written no reader.
		// A probe asks the engine itself, and says the same.
		var locating = locates ? ", -1" : "";

		var element = graph.Types[publication.Rule];

		element = element.Substring(0, element.Length - "[]".Length);

		var returns = $"global::System.Collections.Generic.IEnumerable<{element}>";

		// The form that takes the limits of one call (LimitedOf), which the public one calls; the failures the
		// parts are read with carry them where a reader of the grammar probes the stack.
		var limited  = LimitedOf(publication, tries: false);
		var limiting = parse.Probes && limited is not null;

		file.Line($"/// <summary>Reads <c>{publication.Rule.Name}</c> from a reader, a part at a time.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// The input is read through a buffer that is reused, so what is held is the part");
		file.Line("/// being read and not the input. Each element is handed over as it is read, which");
		file.Line($"/// is why the repetition has to be marked 'recover' ({Section63}, {Section82}).");
		file.Line("/// </remarks>");

		// Where the build traces, the sink set where the call is made is handed to the iterator,
		// whose body runs at the first MoveNext.
		if (tracing is not null)
		{
			using (Form(file, publication, returns, EmittedNameOf(publication), $"global::System.IO.TextReader input{takes}", limited, reads: true))
				file.Line($"return {TracedOf(EmittedNameOf(publication))}({(limited is null ? "" : "limits, ")}input{context}, Tracing_DotGram.Value);");

			file.Line();
		}

		using (tracing is null
			? Form(file, publication, returns, EmittedNameOf(publication), $"global::System.IO.TextReader input{takes}", limited, limiting, lazy: true)
			: file.Block($"static {returns} {TracedOf(EmittedNameOf(publication))}({(limited is null ? "" : "ParserLimits? limits, ")}global::System.IO.TextReader input{takes}, GramTrace? trace)"))
		{
			file.Line($"var window = new {WindowType}(input, {WindowSize});");
			file.Line("var start  = 0;");

			// The furthest any reading got, and what was wanted there, is kept by the window
			// (Window_DotGram.Heard): a refusal is said from it, as over a string.

			// The trivia a whole parse allows before the rule.
			if (trivia is not null)
				Skip(trivia, "Lead");

			for (var i = 0; i < stages.Count; i++)
			{
				var stage  = stages[i];
				var method = stage.Rule is { } rule
					? recognize(rule)
					: parts[i];
				var built  = stage.Rule is { } called ? results.QualifiedOf(called) : null;

				// Only the repetition that was marked steps over a bad element. Another one in
				// the same rule is an ordinary repetition, read for as long as its element
				// matches, as it is over a string.
				var marked = stage.Repeated && recovery is not null && graph.Recoveries.ContainsKey(stage.Node);

				// How many elements it may have, held to as over a string: fewer than its least
				// is a refusal, and its most ends it. The marked one counts what it stepped over
				// too, which its ordinal already does.
				var (least, most) = stage.Node is Node.Repeat(_, var min, var max) ? (min, max) : (0, (int?)null);
				var counted       = stage.Repeated && !marked && (least > 0 || most is not null);
				var count         = marked ? $"ordinal{i}" : $"count{i}";

				file.Line();
				file.Line("// " + Comment(stage));

				// Outside the loop, because it counts the elements of the whole repetition
				// and a rejected one holds its place in the numbering (§8.2).
				if (marked)
					file.Line($"var ordinal{i} = 0;");

				if (counted)
					file.Line($"var count{i} = 0;");

				var loop = stage.Repeated ? file.Block("while (true)") : null;

				if ((counted || marked) && most is { } limit)
				{
					file.Line($"if ({count} >= {limit})");
					file.Then("break;");
					file.Line();
				}

				// The seam of a spaced collection, skipped before anything else is asked
				// at this turn — the continuation probe and the element both begin past
				// it — growing the window while the trivia may continue beyond it.
				if (stage.Repeated && stage.Seam is { } seamRule)
				{
					file.Line($"var seamFailure{i} = new {FailureType}();");
					file.Line($"int seamEnd{i};");
					file.Line();

					using (file.Block("while (true)"))
					{
						file.Line($"seamFailure{i} = {WindowFailure(Places(graph, false, false), PlacesLines(graph, false, false), limiting)};");
						Marked(file, rewinds, $"Seam{i}");
						file.Line(
							$"seamEnd{i}     = {recognize(seamRule)}" +
							$"(window.Span(), start, ref seamFailure{i}{context}{locating});");
						file.Line();

						using (file.Block(
							$"if (((seamEnd{i} < 0 ? seamFailure{i}.Position : seamEnd{i}) >= window.Length || " +
							$"seamFailure{i}.Starved) && !window.Ended)"))
						{
							Rewound(file, rewinds, $"Seam{i}");
							file.Line("window.Extend(ref start);");
							file.Line("continue;");
						}

						file.Line();
						file.Line("break;");
					}

					file.Line();
					Furthest($"seamFailure{i}");
					file.Line($"if (seamEnd{i} >= 0)");
					file.Then($"start = seamEnd{i};");
					file.Line();
				}

				if (stage.Repeated && continuation(i) is { } probe)
				{
					// What the continuation wanted where this turn begins, for a bad element told what
					// would have fit there (§8.2): the continuation tried first, where it got as far.
					// Assigned before they are read where the continuation is asked at every turn; where it waits
					// for the fewest elements, what stands until then is nothing.
					if (marked && recovery is not null && recovery.Explains)
					{
						var unset = least > 0;

						file.Line($"string[]? continued{i}{(unset ? " = null" : "")};");
						file.Line($"global::System.Collections.Generic.List<string[]>? continuedMore{i}{(unset ? " = null" : "")};");
						file.Line($"long continuedAt{i}{(unset ? " = -1L" : "")};");
						file.Line();
					}

					// Not before it has its least: until then an element is owed, and what does not
					// read as one is a bad one, which is how a string reads it too.
					using (marked && least > 0 ? file.Block($"if ({count} >= {least})") : null)
					{
						file.Line($"var continuationFailure{i} = new {FailureType}();");
						file.Line($"var continuationEnd{i} = -1;");
						file.Line();

						using (file.Block("while (true)"))
						{
							file.Line($"continuationFailure{i} = {WindowFailure(Places(graph, false, false), PlacesLines(graph, false, false), limiting)};");
							Marked(file, rewinds, $"Continuation{i}");
							file.Line($"continuationEnd{i} = {probe}(window.Span(), start, ref continuationFailure{i}{context});");
							file.Line();

							using (file.Block(
								$"if (((continuationEnd{i} < 0 ? continuationFailure{i}.Position : continuationEnd{i}) " +
								$">= window.Length || continuationFailure{i}.Starved) && !window.Ended)"))
							{
								Rewound(file, rewinds, $"Continuation{i}");
								file.Line("window.Extend(ref start);");
								file.Line("continue;");
							}

							file.Line();
							file.Line("break;");
						}

						file.Line();

						// What follows the repetition was asked before its element, but over a string an
						// ordinary repetition tries its element first: what the element wanted is said first
						// where the two refused at one place, so the continuation's refusal waits for the
						// element's. A repetition that recovers asks what follows first over a string too.
						if (marked)
						{
							Furthest($"continuationFailure{i}");
							file.Line($"if (continuationEnd{i} >= 0)");
							file.Then("break;");

							if (recovery is not null && recovery.Explains)
							{
								file.Line();
								file.Line($"continued{i}     = continuationFailure{i}.Expected;");
								file.Line($"continuedMore{i} = {(parse.Ties ? $"continuationFailure{i}.ExpectedMore" : "null")};");
								file.Line($"continuedAt{i}   = window.Offset + continuationFailure{i}.Position;");
							}
						}
						else
						{
							file.Line($"if (continuationEnd{i} >= 0)");

							using (file.Block(""))
							{
								Furthest($"continuationFailure{i}", spaced: false);
								file.Line("break;");
							}

							file.Line();
							file.Line($"window.Defer(window.Offset + continuationFailure{i}.Position, continuationFailure{i}.Expected, {(parse.Ties ? $"continuationFailure{i}.ExpectedMore" : "null")});");
						}
					}

					file.Line();
				}

				Read(i, stage, method, built, marked, counted);

				loop?.Dispose();

				if ((counted || marked) && least > 0)
				{
					file.Line();
					file.Line($"if ({count} < {least})");

					using (file.Block(""))
						Refuse(Named(stage), null);
				}
			}

			// And the trivia it allows after it.
			if (trivia is not null)
				Skip(trivia, "Trail");

			// A parse reads the whole input, as over a string: what is left after the last part
			// is not the rule's, and the window may not yet hold whether anything is.
			file.Line();

			using (file.Block("while (start >= window.Length && !window.Ended)"))
				file.Line("window.Extend(ref start);");

			file.Line();
			file.Line("if (start < window.Length)");

			using (file.Block(""))
				Refuse(publication.Rule.Declaration?.Name ?? publication.Rule.Name, "end of input");

			// The furthest a reading that failed got, and what it wanted there, kept as the window moves.
			void Furthest(string failure, bool spaced = true)
			{
				file.Line($"window.Heard(window.Offset + {failure}.Position, {failure}.Expected, {(parse.Ties ? $"{failure}.ExpectedMore" : "null")});");

				if (spaced)
					file.Line();
			}

			// A refusal where the reading stands, said from what the window kept as the reading of the whole
			// input says it (Window_DotGram.Heard): what was wanted at the furthest place, with what is wanted
			// where the reading stands — the end of the input after the last part — beside it where the two are
			// one place. Where nothing was wanted, the input that ran out or did not match `name`.
			void Refuse(string name, string? wanted)
			{
				file.Line(wanted is null
					? "window.Heard(window.Offset + start, null, null);"
					: $"window.Heard(window.Offset + start, new[] {{ {Quoted(wanted)} }}, null);");
				file.Line();
				file.Line("var starved = window.Ended && window.Furthest >= window.Offset + window.Length;");
				file.Line(
					$"var said    = {MatchType}<object?>.Failed(starved ? {OutcomeType}.Starved : {OutcomeType}.NoMatch, " +
					$"starved ? \"Expected more input.\" : \"Input does not match '{EscapeDiagnostic(name)}'.\", window.Furthest, " +
					"window.Said, window.Tied == null || window.Tied.Count == 0 ? null : window.Tied.ToArray()).Error!;");
				file.Line();
				file.Line("throw new global::System.FormatException(");
				file.Then("(said.EndsWith(\".\", global::System.StringComparison.Ordinal) ? said.Substring(0, said.Length - 1) : said) +");
				file.Then(
					"\" at \" + " +
					(graph.Segmented
						? SegmentAt("window.Furthest")
						: "window.Furthest.ToString(global::System.Globalization.CultureInfo.InvariantCulture)") + " + \".\");");
			}

			// Trivia read where nothing is handed over, growing the window while it may go on.
			void Skip(string recognizer, string tag)
			{
				var hands = $"ref triviaFailure{tag}" + (input ? ", null!" : "") + context;

				file.Line();
				file.Line($"var triviaFailure{tag} = new {FailureType}();");
				file.Line($"int triviaEnd{tag};");
				file.Line();

				using (file.Block("while (true)"))
				{
					file.Line($"triviaFailure{tag} = {WindowFailure(Places(graph, false, false), PlacesLines(graph, false, false), limiting)};");
					Marked(file, rewinds, $"Trivia{tag}");
					file.Line($"triviaEnd{tag} = {recognizer}(window.Span(), start, {hands});");
					file.Line();

					using (file.Block(
						$"if (((triviaEnd{tag} < 0 ? triviaFailure{tag}.Position : triviaEnd{tag}) >= window.Length || " +
						$"triviaFailure{tag}.Starved) && !window.Ended)"))
					{
						Rewound(file, rewinds, $"Trivia{tag}");
						file.Line("window.Extend(ref start);");
						file.Line("continue;");
					}

					file.Line();
					file.Line("break;");
				}

				file.Line();
				Furthest($"triviaFailure{tag}");
				file.Line($"if (triviaEnd{tag} >= 0)");
				file.Then($"start = triviaEnd{tag};");
			}

			// Names per stage rather than one set reused: a stage that is not a repetition
			// declares its locals in the method's own scope, and two of them cannot share.
			void Read(int i, Stage stage, string method, string? built, bool marked, bool counted)
			{
				// No whole input from a window, and nothing here can ask for one: a
				// publication whose rules do is refused a stream (Retention, GRAM5001).
				// A stage read by its rule's recognizer is told whether it locates; one read by a probe of
				// its part asks the engine itself (RenderProbe).
				var hands = (built is null ? "ref failure" + i : $"ref failure{i}, out value{i}") +
					(input ? ", null!" : "") + context + (stage.Rule is null ? "" : locating);

				// The stage's rule is read as an entry, which says what its body wanted; over a string it is a
				// call, and a call of a lexeme that read nothing is said by its name.
				var named = stage.Rule is { } read ? parse.Named(read) : null;

				void Element(bool spaced = true)
				{
					if (named is null)
					{
						Furthest($"failure{i}", spaced);

						return;
					}

					file.Line(
						$"window.Heard(window.Offset + failure{i}.Position, end{i} < 0 && failure{i}.Position == start ? {named} : failure{i}.Expected, " +
						$"end{i} < 0 && failure{i}.Position == start ? null : {(parse.Ties ? $"failure{i}.ExpectedMore" : "null")});");

					if (spaced)
						file.Line();
				}

				file.Line($"var failure{i} = new {FailureType}();");

				if (built is not null)
					file.Line($"{built} value{i} = default!;");

				file.Line($"int end{i};");
				file.Line();

				using (file.Block("while (true)"))
				{
					file.Line($"failure{i} = {WindowFailure(Places(graph, false, false), PlacesLines(graph, false, false), limiting)};");
					Marked(file, rewinds, i.ToString(global::System.Globalization.CultureInfo.InvariantCulture));

					if (tracing is null)
						file.Line($"end{i}     = {method}(window.Span(), start, {hands});");
					else
					{
						file.Line(TraceBegin(
							$"read{i}", Named(stage), "start", "engine", "null", null, sink: "trace",
							offset: "window.Offset", failure: $"failure{i}"));
						TracedRead(
							file, $"{method}(window.Span(), start, {hands})", null, declare: false, sink: "trace",
							read: $"read{i}", failure: $"failure{i}", end: $"end{i}");
					}

					file.Line();

					// The same provisional rule `find` reads by: what ran into the end of the
					// window is not an answer while the reader has more.
					using (file.Block(
						$"if (((end{i} < 0 ? failure{i}.Position : end{i}) >= window.Length || " +
						$"failure{i}.Starved) && !window.Ended)"))
					{
						Rewound(file, rewinds, i.ToString(global::System.Globalization.CultureInfo.InvariantCulture));
						file.Line("window.Extend(ref start);");
						file.Line("continue;");
					}

					file.Line();
					file.Line("break;");
				}

				file.Line();

				// A bad element of the marked one is stepped over, and what it failed at goes with it.
				if (marked)
				{
					using (file.Block($"if (end{i} >= 0)"))
						Furthest($"failure{i}", spaced: false);

					file.Line();
				}
				else
					Element();

				if (marked && recovery is not null)
				{
					// The complete continuation was tried before the element. A failed
					// element with remaining input is therefore an error, including a
					// mismatch on its first token. EOF cannot supply another recovery.
					using (file.Block($"if (end{i} < 0)"))
					{
						// The end, where no bad element can begin: what it failed at is the parse's.
						using (file.Block("if (start >= window.Length && window.Ended)"))
						{
							Element(spaced: false);
							file.Line("break;");
						}
						file.Line();
						file.Line("var from = start;");
						file.Line("var to   = start;");
						file.Line("var at   = -1;");

						// Whether the element read nothing, which a lexeme's name says (Named), told before the
						// window moves under the place its failure holds.
						if (named is not null)
							file.Line($"var unbegun = failure{i}.Position == start;");

						// Whether the continuation tried first got as far as the element, told before the
						// window moves: what it wanted is then what would have fit there too.
						if (recovery.Explains && continuation(i) is not null)
							file.Line($"var together = continuedAt{i} == window.Offset + failure{i}.Position;");

						// How far past its start the element got, which stays true when the
						// window moves under it while the synchronization is looked for.
						if (recovery.Words || recovery.Asks.Contains("parserFailurePosition") ||
							recovery.Asks.Contains("parserFailureLine") || recovery.Asks.Contains("parserFailureColumn"))
							file.Line($"var reached = failure{i}.Reach - from;");
						file.Line();

						var starts = SyncStarts(recovery, graph);

						using (file.Block("while (true)"))
						{
							using (file.Block("while (to <= window.Length)"))
							{
								// Only where the synchronization can begin: each place it is asked at is a
								// reading of its own, and asked at every character of a corrupted line a
								// megabyte long that was most of what stepping over it cost. The end of the
								// window is asked as before, which is where it is refilled.
								if (starts is not null)
								{
									file.Line(
										"var syncAhead = " + (starts.Length switch
										{
											1    => $"global::System.MemoryExtensions.IndexOf(window.Span().Slice(to), {Char(starts[0])});",
											<= 3 => $"global::System.MemoryExtensions.IndexOfAny(window.Span().Slice(to), {string.Join(", ", starts.Select(Char))});",
											_    => $"global::System.MemoryExtensions.IndexOfAny(window.Span().Slice(to), global::System.MemoryExtensions.AsSpan({Quoted(starts)}));",
										}));
									file.Line("to = syncAhead < 0 ? window.Length : to + syncAhead;");
									file.Line();
								}

								file.Line($"var syncFailure = {WindowFailure(Places(graph, false, false), PlacesLines(graph, false, false), limiting)};");
								file.Line($"at = {sync}(window.Span(), to, ref syncFailure{context});");
								file.Line();

								// Retry this candidate after refill: advancing here skips the first
								// new character or loses a multi-character separator split by a read.
								using (file.Block("if ((syncFailure.Starved || (at < 0 ? syncFailure.Position : at) >= window.Length) && !window.Ended)"))
								{
									file.Line("at = -1;");
									file.Line("break;");
								}
								file.Line();
								file.Line("if (at > to)");
								file.Then("break;");
								file.Line();
								file.Line("at = -1;");
								file.Line("to++;");
							}

							file.Line();
							file.Line("if (at >= 0 || window.Ended)");
							file.Then("break;");
							file.Line();

							// Extended from `from` and not from `start`: what is being
							// looked for is where this element ends, and the element
							// begins at `from`. Dropping to `start` would throw away the
							// front of the very thing about to be handed over — and put
							// `from` before the window, which is nowhere.
							file.Line("var ahead = to - from;");
							file.Line("var after = start - from;");
							file.Line();
							file.Line("window.Extend(ref from);");
							file.Line();
							file.Line("start = from + after;");
							file.Line("to    = from + ahead;");
						}

						file.Line();
						file.Line("if (at < 0)");
						file.Then("to = at = window.Length;");
						file.Line();

						EmitStreamedRejection(
							file, graph, publication, recovery, factory, i, Named(stage), named,
							recovery.Explains && continuation(i) is not null);

						file.Line("start = at;");
						file.Line("continue;");
					}
				}
				else if (stage.Repeated)
				{
					file.Line($"if (end{i} < 0)");
					file.Then("break;");
				}
				else
				{
					file.Line($"if (end{i} < 0)");

					using (file.Block(""))
						Refuse(Named(stage), null);
				}

				file.Line();

				if (built is not null)
					file.Line($"yield return value{i};");

				if (marked)
					file.Line($"ordinal{i}++;");

				if (counted)
					file.Line($"count{i}++;");

				file.Line($"start = end{i};");
			}
		}

		file.Line();

		EmitOverLines(
			file,
			PublishedAccess(publication),
			$"global::System.Collections.Generic.IEnumerable<{element}>",
			publication.MethodName,
			results.MemberOf(EmittedNameOf(publication)),
			publication.Rule.Name,
			takes,
			publication.Joined,
			limited is null ? null : (limited, results.MemberOf(limited)));
	}

	/// <summary>
	/// Where a streamed reading over segments was refused, as its forms over a list say it: the
	/// segment and the offset in it, both from 1, which the window counts at the joiner.
	/// </summary>
	/// <param name="absolute">The position in the whole input, which the window holds or ends at.</param>
	static string SegmentAt(string absolute)
	{
		var held = $"(int)global::System.Math.Min(window.Length, {absolute} - window.Offset)";

		return SpokenPlace($"window.LineAt({held})", $"window.ColumnAt({held})");
	}

	static string Comment(Stage stage)
	{
		return stage.Rule is { } rule
			? (stage.Repeated ? "every " : "") + rule.Name
			: stage.Node.ToString();
	}

	static string Named(Stage stage)
	{
		return stage.Rule?.Name ?? stage.Node.ToString();
	}

	static string EscapeDiagnostic(string value)
	{
		return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	/// <summary>
	/// What a streamed parse does with an element it could not read (§8.2, §8.3).
	/// </summary>
	/// <remarks>
	/// The same two answers as over a string, reached the same way: with a <c>=&gt;</c> the
	/// rejection takes its place in the sequence, and without one it is dropped and told to
	/// the hook. The names are supplied from the window rather than from a span, because
	/// only the window knows how far into the whole input it is — a line number counted
	/// inside the buffer would restart every time the buffer moved.
	/// </remarks>
	/// <param name="named">What the element's rule is said by where it read nothing (StreamedParse.Named), or null.</param>
	/// <param name="continued">
	/// Whether what the continuation tried first wanted where it got as far as the element is said before
	/// what the element wanted, as over a string (§8.2): <c>end of input or 'a'</c>.
	/// </param>
	static void EmitStreamedRejection(
		Writer file, RecognitionGraph graph, Publication publication, Recovery recovery,
		string factory, int stage, string element, string? named, bool continued = false)
	{
		// The element is read on a failure of its own, so all that is recorded at the place is its.
		var sets   = named is null
			? $"Expecting_DotGram(ref failure{stage}, failure{stage}.Reach, -1, 0)"
			: $"(unbegun ? {named} : Expecting_DotGram(ref failure{stage}, failure{stage}.Reach, -1, 0))";

		if (continued)
			sets = $"Continued_DotGram(together ? continued{stage} : null, together ? continuedMore{stage} : null, {sets})";

		var once   = Machine.WordsOnce(recovery, sets);
		var wanted = once is null ? $"Wanted_DotGram({sets})" : "wanted";

		string Supplied(string name)
		{
			return name switch
			{
				"parserText" => "window.Text(from, to - from)",
				"parserPosition" => "window.Offset + from",
				"parserOrdinal" => $"ordinal{stage}",
				"parserLine" => "window.LineAt(from)",
				"parserColumn" => "window.ColumnAt(from)",
				// Where in the input, as every other place a streamed reading hands out: the window's
				// offset added, in the `int` a span holds, which says so rather than wrap. A recovery
				// factory may ask for it, which no stream refuses (Retention refuses a span a
				// construction asks for).
				"parserSpan" => $"new SourceSpan({WindowType}.Placed(window.Offset + from), to - from)",
				"parserFailurePosition" => "window.Offset + from + reached",
				"parserFailureLine" => "window.LineAt(from + reached)",
				"parserFailureColumn" => "window.ColumnAt(from + reached)",
				"parserExpected" => $"Expected_DotGram({wanted}, \"{element}\")",
				"parserMessage" => $"Rejected_DotGram({wanted}, \"{element}\", " +
					SpokenPlace("window.LineAt(from + reached)", "window.ColumnAt(from + reached)") + ")",
				_ => "default",
			};
		}

		if (recovery.Factory is null)
		{
			file.Line(
				$"{RecoveredMethod}(\"{element}\", {Supplied("parserText")}, " +
				$"{Supplied("parserPosition")}, {Supplied("parserLine")}, " +
				$"{Supplied("parserColumn")}, ordinal{stage}, {Supplied("parserMessage")});");
		}
		else
		{
			var arguments = new List<string>();

			foreach (var name in recovery.Asks)
				arguments.Add(Supplied(name));

			if (once is not null)
				file.Line(once);

			file.Line($"yield return {factory}({string.Join(", ", arguments)});");
		}

		file.Line($"ordinal{stage}++;");
	}

	/// <summary>
	/// One part of a streamed <c>parse</c>: what to recognize, and what becomes of it.
	/// </summary>
	/// <param name="Rule">The rule to call, or null for a part that yields nothing.</param>
	/// <param name="Repeated">Whether it is read until it stops matching.</param>
	/// <param name="Node">What it came from, for the comment above it.</param>
	/// <param name="Seam">
	/// For a repeated stage of a spaced collection: the trivia rule the driver skips
	/// before each element, §4.5's seam between the turns.
	/// </param>
	/// <param name="Turn">
	/// For a repeated stage that is not a call of a rule: what one turn reads, which the driver
	/// reads until it stops matching.
	/// </param>
	sealed record Stage(RuleSymbol? Rule, bool Repeated, Node Node, RuleSymbol? Seam = null, Node? Turn = null);

	/// <summary>
	/// A published rule broken into the parts a streamed parse reads one at a time.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Only the operands of the rule itself, and only ones that are calls: what a stage
	/// hands over has to be a whole value of a rule, because that is the unit the parse
	/// commits to when it yields. Anything else in the sequence — <c>eof</c>, a literal
	/// separator, <c>trivia</c> — is recognized and contributes nothing, which is exactly
	/// what §4.1 case 2 already says of it.
	/// </para>
	/// <para>
	/// Null when the rule is not that shape. There is no attempt to be clever here: a
	/// grammar this cannot decompose gets the reason and no overload, which is better than
	/// a driver that quietly reads something else.
	/// </para>
	/// </remarks>
	/// <summary>Whether a call is the rule's own seam — the trivia §4.5 weaves.</summary>
	static bool IsSeamOf(RecognitionGraph graph, RuleSymbol rule, RuleSymbol called)
	{
		return graph.Trivia.TryGetValue(rule, out var seam) &&
		seam is Node.Call(var trivia, _) &&
		ReferenceEquals(trivia, called);
	}

	static IReadOnlyList<Stage>? StagesOf(RecognitionGraph graph, RuleSymbol rule)
	{
		var parts  = graph.PartsOf(rule);
		var stages = new List<Stage>(parts.Count);

		foreach (var part in parts)
			switch (part)
			{
				case Node.Capture(_, Node.Call(var called, _)):
					stages.Add(new Stage(called, Repeated: false, part));
					break;

				case Node.Repeat(Node.Capture(_, Node.Call(var called, _)), _, _):
					stages.Add(new Stage(called, Repeated: true, part));
					break;

				// A spaced collection: the turn §4.5 seamed. The driver reads the seam
				// and the element in turn, the same two reads the in-memory engine makes.
				case Node.Repeat(
					Node.Sequence([Node.Call(var seam, _), Node.Capture(_, Node.Call(var spaced, _))]),
					_, _) when IsSeamOf(graph, rule, seam):
					stages.Add(new Stage(spaced, Repeated: true, part, seam));
					break;

				// A repetition of anything else hands over nothing, and is still read a turn
				// at a time, the window moving between the turns: read as one part, the window
				// would hold the whole run, `('#' & eol)*` a line more at every turn. Where it
				// ends the analysis settled turn by turn (Retention.StreamedParse), as it does
				// for a repetition of a rule. Not the marked one, which recovers inside the
				// part as over a string, nor an option, which is one turn whichever way it is read.
				case Node.Repeat(var turn, _, var most) when most != 1 && !graph.Recoveries.ContainsKey(part):
					stages.Add(new Stage(null, Repeated: true, part, Turn: turn));
					break;

				// Consumes and yields nothing. A capture of something that is not a call
				// would be a value with no rule to recognize it on its own, so it is not one
				// of these — it is what makes the rule undecomposable.
				case Node.Capture:
					return null;

				default:
					stages.Add(new Stage(null, Repeated: false, part));
					break;
			}

		return stages;
	}

	/// <summary>
	/// Whether a reading of the grammar looks at the character before where it begins: a word literal
	/// under <c>wordboundary</c> refuses after a word character (§4.6). A window refilled under a reading
	/// keeps that character then, or the reading would take the end of a word for the start of the input.
	/// </summary>
	static bool LooksBehind(RecognitionGraph graph)
	{
		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Reading(body, graph))
				if (node is Node.Behind)
					return true;

		return false;
	}

	/// <summary>Whether anything in this grammar reads through a window.</summary>
	internal static bool Streaming(RecognitionGraph graph, bool overKinds = false)
	{
		foreach (var publication in graph.Publications)
			if (Streams(graph, publication, overKinds))
				return true;

		return false;
	}

	/// <summary>
	/// Whether a reading through a window tells the machine where what the window holds begins in
	/// the input: where a value is told the range it was read over (<c>LocationType</c>), where the
	/// marks over it were placed (<c>parserMarks</c>), or where a guard's rule began (<c>parserSpan</c>
	/// in a <c>when</c>), those are places in the input, and the window has let go of what came before
	/// it. Every reading of the window is told, the probes of what follows a repetition, the trivia
	/// and the synchronization included: a guard they run may build a located value.
	/// </summary>
	/// <remarks>
	/// Carried on the failure, which every recognizer is handed already (<c>Failure.Origin</c>):
	/// the reading writes it where it hands the machine the window, the engine keeps it on its
	/// parser, and the walk that builds the values adds it to every place it tells. A grammar that
	/// locates nothing, or is read through no window, carries none of it.
	/// </remarks>
	/// <param name="bufferedInput">
	/// Whether the reader forms read a buffer instead (<c>BufferedInput</c>), whose places are the
	/// input's already: then no publication reads through a window.
	/// </param>
	internal static bool Places(RecognitionGraph graph, bool overKinds, bool bufferedInput)
	{
		return ReadsWindow(graph, overKinds, bufferedInput) &&
			(graph.Located.Count > 0 || Machine.NamesMarks(graph) || GuardsAskSpan(graph) ||
			 PlacedRecoveries(graph, overKinds, bufferedInput).Count > 0);
	}

	/// <summary>
	/// Whether a place read through the window is told as an <c>int</c> (<c>Window_DotGram.Placed</c>): where
	/// the machine is told where the window begins (<see cref="Places"/>, whichever way the reader forms read),
	/// or where a recovery the reading steps over asks for its span.
	/// </summary>
	internal static bool TellsOrigin(RecognitionGraph graph, bool overKinds)
	{
		return Places(graph, overKinds, false) ||
			ReadsWindow(graph, overKinds, false) && graph.Recoveries.Values.Any(static recovery => recovery.Asks.Contains("parserSpan"));
	}

	/// <summary>Whether a publication of the grammar reads through a window.</summary>
	static bool ReadsWindow(RecognitionGraph graph, bool overKinds, bool bufferedInput)
	{
		if (overKinds || bufferedInput)
			return false;

		foreach (var publication in graph.Publications)
			if (!publication.BufferedInput && Streams(graph, publication, overKinds))
				return true;

		return false;
	}

	/// <summary>
	/// The recoveries of a grammar read through a window that the engine reads there and that tell their
	/// host a place: those in a rule the engine reads out of a window — an element, a seam, the trivia, a
	/// probe of what follows, a synchronization, a <c>find</c>'s rule — and in every rule those reach, but
	/// not the marked repetition a streamed parse steps over itself, whose places the reading tells from
	/// the window (<see cref="EmitStreamedRejection"/>), unless the engine reaches it too. One without a
	/// <c>=&gt;</c> tells the hook where it was, and so does one that asks for a place by name. A recovery
	/// no window reaches is read over a string or a buffer only, and is told nothing.
	/// </summary>
	internal static IReadOnlyList<Recovery> PlacedRecoveries(RecognitionGraph graph, bool overKinds, bool bufferedInput)
	{
		var placed = new List<Recovery>();

		if (!ReadsWindow(graph, overKinds, bufferedInput) || graph.Recoveries.Count == 0)
			return placed;

		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		// What the engine reads under a node: the repetitions there that recover, and the rules it calls.
		void Read(Node node, Node? stepped)
		{
			foreach (var each in NodeWalk.Reading(node, graph))
			{
				if (!ReferenceEquals(each, stepped) && graph.Recoveries.TryGetValue(each, out var recovery) &&
					!placed.Exists(one => ReferenceEquals(one, recovery)) &&
					(recovery.Factory is null || recovery.Asks.Any(static name => Array.IndexOf(Placing, name) >= 0)))
				{
					placed.Add(recovery);
				}

				if (each is Node.Call(var called, _))
					pending.Push(called);
			}
		}

		foreach (var publication in graph.Publications)
		{
			if (publication.BufferedInput || !Streams(graph, publication, overKinds))
				continue;

			// A parse read a stage at a time: the reading reads the rule, the engine its parts, and the
			// repetition it steps over is the reading's own; its element and its synchronization are
			// the engine's. Anything else the engine reads whole.
			if (publication.Kind == PublishKind.Parse && StagesOf(graph, publication.Rule) is { } stages)
				foreach (var stage in stages)
					Read(stage.Node, stage.Repeated ? stage.Node : null);
			else
				pending.Push(publication.Rule);

			if (graph.Trivia.TryGetValue(publication.Rule, out var trivia))
				Read(trivia, null);
		}

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!seen.Add(rule))
				continue;

			if (graph.Bodies.TryGetValue(rule, out var body))
				Read(body, null);

			if (graph.Trivia.TryGetValue(rule, out var trivia))
				Read(trivia, null);
		}

		return placed;
	}

	/// <summary>
	/// The characters a recovery's synchronization can begin with, where they are few enough to be
	/// searched for at once; null where they are not known or not few.
	/// </summary>
	/// <remarks>
	/// The first set is a superset, which is the direction a search may err in: a place it skips
	/// is one where the synchronization refuses its first character, and so one it would have
	/// refused there anyway. Where nothing useful is known — a predicate of the host, a category,
	/// a choice computed in C# — every place is asked, as it was; and so where the synchronization
	/// begins with a repetition that recovers, which steps over a bad first element whatever
	/// character it begins with (<see cref="FirstSets.LedByRecovery"/>): the first set says what a
	/// good one begins with, and the synchronization can begin anywhere.
	/// </remarks>
	static string? SyncStarts(Recovery recovery, RecognitionGraph graph)
	{
		const int Few = 8;

		if (FirstSets.LedByRecovery(recovery.Sync, graph))
			return null;

		var first = FirstSets.Of(recovery.Sync, graph);

		if (!first.IsKnown)
			return null;

		var starts = new List<char>();

		foreach (var range in first.Ranges)
		{
			if (range.To - range.From >= Few - starts.Count)
				return null;

			// Counted in an int: a range that ends at the last code unit would wrap a char.
			for (int one = range.From; one <= range.To; one++)
				starts.Add((char)one);
		}

		return starts.Count == 0 ? null : new string([.. starts]);
	}

	/// <summary>The names a recovery is handed that say where.</summary>
	static readonly string[] Placing =
	[
		"parserPosition", "parserSpan", "parserFailurePosition", "parserLine", "parserColumn",
		"parserFailureLine", "parserFailureColumn", "parserMessage",
	];

	/// <summary>Whether a recovery tells a line or a column, its message's place included.</summary>
	internal static bool TellsLines(Recovery recovery)
	{
		return recovery.Factory is null || recovery.Asks.Any(static name =>
			name is "parserLine" or "parserColumn" or "parserFailureLine" or "parserFailureColumn" or "parserMessage");
	}

	/// <summary>Whether a recovery the engine reads out of a window tells a line or a column.</summary>
	internal static bool PlacesLines(RecognitionGraph graph, bool overKinds, bool bufferedInput)
	{
		return PlacedRecoveries(graph, overKinds, bufferedInput).Any(TellsLines);
	}

	/// <summary>Whether a guard of the grammar asks where its rule has got (<c>parserSpan</c>).</summary>
	static bool GuardsAskSpan(RecognitionGraph graph)
	{
		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Guard { Text: var condition } && Uses(graph, condition, "parserSpan"))
					return true;

		return false;
	}

	/// <summary>
	/// A failure for a reading of what the window holds, told where the window begins where the
	/// grammar locates its values (<see cref="Places"/>).
	/// </summary>
	/// <param name="lines">
	/// Whether the lines before the window are told too, for a recovery that says a line or a column:
	/// the lines the window let go of, the characters of its first line it let go of, and whether a
	/// <c>\n</c> it begins with closes a <c>\r</c> it let go of, which a count over what it holds would
	/// take for a line of its own.
	/// </param>
	static string WindowFailure(bool places, bool lines = false, bool limits = false)
	{
		// And the limits of the call, where the reader reads them (Failure.Limits).
		var limited = limits ? ", Limits = limits" : "";

		return !places
			? limits ? $"new {FailureType} {{ Limits = limits }}" : $"new {FailureType}()"
			: !lines
			? $"new {FailureType} {{ Origin = window.Offset{limited} }}"
			: $"new {FailureType} {{ Origin = window.Offset, OriginLine = window.LineAt(0) - 1, OriginColumn = window.ColumnAt(0) - 1, " +
			  $"OriginSkip = window.Length > 0 && window.Span()[0] == '\\n' && window.LineAt(1) == window.LineAt(0) ? 1 : 0{limited} }}";
	}

	/// <summary>Whether a publication can be read a window at a time (<see cref="Retention.Streams"/>).</summary>
	static bool Streams(RecognitionGraph graph, Publication publication, bool overKinds = false)
	{
		return Retention.Streams(graph, publication, overKinds);
	}
}
