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
		var none    = publication.Joined
			? "\"Expected at least one element at \" + At_DotGram(input, 0) + \".\""
			: "\"Expected at least one element at 0.\"";
		var starved = "failure.OutOfInput == failure.Position + 1 || failure.Position >= input.Length";
		var ends    = publication.YieldMinimum > 0 ? "start > 0" : null;

		file.Line("/// <summary>Lazily parses consecutive elements; malformed input throws during enumeration.</summary>");

		// The form that takes the limits of one call (LimitedOf), which the public one calls; its failures
		// carry them where the reader probes the stack.
		var limited  = LimitedOf(publication, tries: false);
		var limiting = limited is null ? "" : "ParserLimits? limits, ";
		var limits   = limited is null ? "" : "limits, ";
		var fresh    = text.Probes && limited is not null
			? publication.YieldRecovery ? " { Limits = limits, RecoveryOrdinal = ordinal++ };" : " { Limits = limits };"
			: publication.YieldRecovery ? " { RecoveryOrdinal = ordinal++ };" : ";";

		if (tracing is not null)
		{
			using (Form(file, publication, type, EmittedNameOf(publication), $"string input{takes}", limited, reads: true))
				file.Line($"return {TracedOf(EmittedNameOf(publication))}({limits}input{gives}, Tracing_DotGram.Value);");

			file.Line();
			file.Line($"/// <summary>What <c>{EmittedNameOf(publication)}</c> enumerates, reporting to the sink that was set where it was called.</summary>");
		}

		using (tracing is null
			? Form(file, publication, type, EmittedNameOf(publication), $"string input{takes}", limited, text.Probes)
			: file.Block($"static {type} {TracedOf(EmittedNameOf(publication))}({limiting}string input{takes}, GramTrace? trace)"))
		{
			if (publication.YieldRecovery) file.Line("var ordinal = 0;");
			file.Line("if (input == null) throw new global::System.ArgumentNullException(nameof(input));");
			if (publication.YieldMinimum > 0)
				file.Line($"if (input.Length == 0) throw new global::System.FormatException({none});");
			using (file.Block("for (var start = 0; start < input.Length; )"))
			{
				if (tracing is null)
				{
					file.Line($"var failure = new {FailureType}()" + fresh);
					file.Line($"var end = {MethodOf(publication.Rule)}(global::System.MemoryExtensions.AsSpan(input), start{hands});");

					using (file.Block("if (end <= start)"))
						ThrowElementRefusal(file, name, starved, place, ends, tied ? "Handed_DotGram" : null, sink: null);
				}
				else
				{
					file.Line($"var failure = new {FailureType}()" + fresh);
					file.Line(TraceBegin("read", name, "start", machine, "input", null, sink: "trace"));
					TracedRead(file, $"{MethodOf(publication.Rule)}(global::System.MemoryExtensions.AsSpan(input), start{hands})", built, declare: true, sink: "trace");

					using (file.Block("if (end <= start)"))
						ThrowElementRefusal(file, name, starved, place, ends, tied ? "Tied_DotGram" : null, sink: "trace");
				}

				file.Line(publication.YieldBatch ? "foreach (var item in recognized) yield return item;" : "yield return recognized;");
				file.Line("start = end;");
			}
		}
	}
}
