using System;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	/// <param name="text">
	/// The publication's names and arguments. In a trace build its <c>Tracing</c> is what it numbers
	/// by: the iterator is then a method of its own, handed the sink by one that is not an iterator,
	/// so that the sink is the one set where the call was made rather than where the first element
	/// was asked for.
	/// </param>
	/// <param name="tied">
	/// Whether the machine records the sets that tied with the furthest refusal, which a refused
	/// element's message says beside the rest, as a parse's does; a flat reader without them has none.
	/// </param>
	static void EmitYield(Writer file, PublicationText text, string hands, bool tied)
	{
		var (publication, takes, gives, tracing, name, machine, built) =
			(text.Publication, text.Takes, text.Gives, text.Tracing, text.Name, text.Machine, text.Built);

		var type = $"global::System.Collections.Generic.IEnumerable<{publication.ResultType!.Element}>";

		// Over segments the text is the segments joined, and a place in it is said as a segment and
		// an offset in it, as the other forms say it (SegmentEmitter); elsewhere as an offset.
		var place   = publication.Joined
			? "At_DotGram(input, failure.Position)"
			: "failure.Position.ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
		var starved = "failure.OutOfInput == failure.Position + 1 || failure.Position >= input.Length";
		var ends    = publication.YieldMinimum > 0 ? "start > 0" : null;

		// A collection that must hold an element reads one even from empty input, and so is refused
		// there as its parse is, by what the element wanted.
		var more    = publication.YieldMinimum > 0 ? "start < input.Length || start == 0" : "start < input.Length";

		file.Line("/// <summary>Lazily parses consecutive elements; malformed input throws during enumeration.</summary>");

		// The form that takes the limits of one call (LimitedOf), which the public one calls; its failures
		// carry them where the reader probes the stack.
		var limited  = LimitedOf(publication, tries: false);
		var limiting = limited is null ? "" : "ParserLimits? limits, ";
		var limits   = limited is null ? "" : "limits, ";
		var fresh    = text.Probes && limited is not null
			? publication.YieldRecovery ? " { Limits = limits, RecoveryOrdinal = ordinal++ };" : " { Limits = limits };"
			: publication.YieldRecovery ? " { RecoveryOrdinal = ordinal++ };" : ";";

		// Where the reader says refusals by the rule, an element is read recording, and its refusal says what the recorder
		// holds at the furthest place. The elements of one enumeration take turns with one recorder, made new for each.
		var said = text.Said is { } number ? $"Said_DotGram(failure.Refusals, failure.Position, {number}, starved)?.Invoke()" : null;

		if (said is not null)
			fresh = fresh == ";"
				? $" {{ Refusals = refusals.Reset({text.Said}) }};"
				: fresh.Substring(0, fresh.Length - " };".Length) + $", Refusals = refusals.Reset({text.Said}) }};";

		if (tracing is not null)
		{
			using (Form(file, publication, type, EmittedNameOf(publication), $"{text.Input}{takes}", limited, reads: true))
				file.Line($"return {TracedOf(EmittedNameOf(publication))}({limits}input{gives}, Tracing_DotGram.Value);");

			file.Line();
			file.Line($"/// <summary>What <c>{EmittedNameOf(publication)}</c> enumerates, reporting to the sink that was set where it was called.</summary>");
		}

		using (tracing is null
			? Form(file, publication, type, EmittedNameOf(publication), $"{text.Input}{takes}", limited, text.Probes, lazy: true)
			: file.Block($"static {type} {TracedOf(EmittedNameOf(publication))}({limiting}string input{takes}, GramTrace? trace)"))
		{
			if (publication.YieldRecovery) file.Line("var ordinal = 0;");
			if (said is not null) file.Line($"var refusals = {SaidTables.Tables}.Recorder({text.Said});");
			using (file.Block($"for (var start = 0; {more}; )"))
			{
				if (tracing is null)
				{
					file.Line($"var failure = new {FailureType}()" + fresh);
					file.Line($"var end = {MethodOf(publication.Rule)}(global::System.MemoryExtensions.AsSpan(input), start{hands});");

					using (file.Block("if (end <= start)"))
						ThrowElementRefusal(file, name, starved, place, ends, tied ? "Handed_DotGram" : null, sink: null, text.Named, said);
				}
				else
				{
					file.Line($"var failure = new {FailureType}()" + fresh);
					file.Line(TraceBegin("read", name, "start", machine, "input", null, sink: "trace"));
					TracedRead(file, $"{MethodOf(publication.Rule)}(global::System.MemoryExtensions.AsSpan(input), start{hands})", built, declare: true, sink: "trace");

					using (file.Block("if (end <= start)"))
						ThrowElementRefusal(file, name, starved, place, ends, tied ? "Tied_DotGram" : null, sink: "trace", text.Named, said);
				}

				file.Line(publication.YieldBatch ? "foreach (var item in recognized) yield return item;" : "yield return recognized;");
				file.Line("start = end;");
			}
		}
	}
}
