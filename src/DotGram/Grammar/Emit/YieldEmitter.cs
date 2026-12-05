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
	static void EmitYield(Writer file, PublicationText text, string hands)
	{
		var (publication, takes, gives, tracing, name, machine, built) =
			(text.Publication, text.Takes, text.Gives, text.Tracing, text.Name, text.Machine, text.Built);

		var type = $"global::System.Collections.Generic.IEnumerable<{publication.ResultType!.Element}>";

		// Over segments the text is the segments joined, and a place in it is said as a segment and
		// an offset in it, as the other forms say it (SegmentEmitter).
		var failed = publication.Joined
			? "\"Invalid element at \" + At_DotGram(input, failure.Position) + \".\""
			: "\"Invalid element at offset \" + failure.Position.ToString() + \".\"";
		var none   = publication.Joined ? "line 1, column 1" : "offset 0";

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
			using (Form(file, publication, type, EmittedNameOf(publication), $"string input{takes}", limited, reads: true, wraps: true))
				file.Line($"return {TracedOf(EmittedNameOf(publication))}({limits}input{gives}, Tracing_DotGram.Value);");

			file.Line();
			file.Line($"/// <summary>What <c>{EmittedNameOf(publication)}</c> enumerates, reporting to the sink that was set where it was called.</summary>");
		}

		using (tracing is null
			? Form(file, publication, type, EmittedNameOf(publication), $"string input{takes}", limited, text.Probes, wraps: false)
			: file.Block($"static {type} {TracedOf(EmittedNameOf(publication))}({limiting}string input{takes}, GramTrace? trace)"))
		{
			if (publication.YieldRecovery) file.Line("var ordinal = 0;");
			file.Line("if (input == null) throw new global::System.ArgumentNullException(nameof(input));");
			if (publication.YieldMinimum > 0)
				file.Line($"if (input.Length == 0) throw new global::System.FormatException(\"Expected at least one element at {none}.\");");
			using (file.Block("for (var start = 0; start < input.Length; )"))
			{
				if (tracing is null)
				{
					file.Line($"var failure = new {FailureType}()" + fresh);
					file.Line($"var end = {MethodOf(publication.Rule)}(global::System.MemoryExtensions.AsSpan(input), start{hands});");
					file.Line($"if (end <= start) throw new global::System.FormatException({failed});");
				}
				else
				{
					file.Line($"var failure = new {FailureType}()" + fresh);
					file.Line(TraceBegin("read", name, "start", machine, "input", null, sink: "trace"));
					TracedRead(file, $"{MethodOf(publication.Rule)}(global::System.MemoryExtensions.AsSpan(input), start{hands})", built, declare: true, sink: "trace");

					using (file.Block("if (end <= start)"))
					{
						file.Line($"var message = {failed};");
						file.Line();
						file.Line("if (trace != null && trace.HearsRejections)");
						file.Then("trace.Rejected(failure.Position, message);");
						file.Line();
						file.Line("throw new global::System.FormatException(message);");
					}
				}

				file.Line(publication.YieldBatch ? "foreach (var item in recognized) yield return item;" : "yield return recognized;");
				file.Line("start = end;");
			}
		}
	}
}
