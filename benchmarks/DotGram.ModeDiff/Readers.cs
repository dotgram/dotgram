using System;
using System.Linq;
using System.Reflection;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Tests;

namespace DotGram.ModeDiff;

/// <summary>Reading a text: by a compiled parser's publication, and by the model.</summary>
static class Readers
{
	/// <summary>
	/// The publication <paramref name="method"/> of <paramref name="host"/> in <paramref name="package"/>, asked through
	/// its overload that takes a text and nothing it has to be given.
	/// </summary>
	public static Func<string,Answer> Parser(Assembly package, string host, string method)
	{
		var type   = package.GetType(host, throwOnError: true)!;
		var chosen = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
			.Where(one => one.Name == method && !one.IsGenericMethod)
			.Where(static one => one.GetParameters() is { Length: > 0 } all && all[0].ParameterType == typeof(string) && all.Skip(1).All(static p => p.HasDefaultValue))
			.OrderBy(static one => one.GetParameters().Length)
			.FirstOrDefault()
			?? throw new InvalidOperationException(
				$"No '{method}' of {host} reads a text alone. It has: {string.Join("; ", type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(one => one.Name.Contains("Parse", StringComparison.Ordinal)).Select(static one => one.ToString()).Take(30))}");
		var others = chosen.GetParameters().Skip(1).Select(static one => one.DefaultValue).ToArray();

		return text =>
		{
			try
			{
				var match   = chosen.Invoke(null, [text, .. others])!;
				var of      = match.GetType();
				var success = (bool)of.GetProperty("IsSuccess")!.GetValue(match)!;

				if (success)
					return new Answer("Success", 0, Written.Of(of.GetProperty("Value")!.GetValue(match)));

				var outcome = of.GetProperty("Outcome")!.GetValue(match)!.ToString()!;

				return new Answer(
					outcome == "Incomplete" ? "Starved" : outcome,
					Convert.ToInt64(of.GetProperty("Position")!.GetValue(match), System.Globalization.CultureInfo.InvariantCulture),
					(string?)of.GetProperty("Error")!.GetValue(match) ?? "");
			}
			catch (TargetInvocationException exception)
			{
				return new Answer("Threw", 0, exception.InnerException!.GetType().Name);
			}
		};
	}

	/// <summary>The rule of <paramref name="graph"/> published as <paramref name="method"/>.</summary>
	public static RuleSymbol Published(RecognitionGraph graph, string method)
	{
		return graph.Publications.First(one => one.MethodName == method).Rule;
	}

	/// <summary>
	/// What the model says of a text, held to the reading over characters the way the tests hold it: where the model meets
	/// a guard it cannot ask, it is asked again taking the guard to hold, and counts only where it then refuses where and
	/// as the reading did, with no guard taken at that place. Null, with why, where it cannot read the text.
	/// </summary>
	public static (Answer? Answer, string Note) Model(RecognitionGraph graph, RuleSymbol rule, string text, Answer characters)
	{
		// One at a time on a graph: the model keeps what it works out about a grammar's rules beside the graph, unguarded.
		lock (graph)
		{
			return Read(graph, rule, text, characters);
		}
	}

	static (Answer? Answer, string Note) Read(RecognitionGraph graph, RuleSymbol rule, string text, Answer characters)
	{
		try
		{
			return (Said(DiagnosticModel.Read(graph, rule, text)), "");
		}
		catch (DiagnosticModel.CannotInterpret why)
		{
			try
			{
				var assumed = DiagnosticModel.Read(graph, rule, text, guardsHold: true);
				var said    = Said(assumed);

				if (said.IsSuccess || said.Position != characters.Position || said.Outcome != characters.Outcome ||
					assumed.GuardsAssumedAt.Contains(assumed.Position))
					return (null, why.Message);

				return (said, "guards taken to hold");
			}
			catch (DiagnosticModel.CannotInterpret again)
			{
				return (null, again.Message);
			}
		}

		static Answer Said(DiagnosticModel.Answer answer)
		{
			if (answer.IsSuccess)
				return new Answer("Success", 0, "");

			return new Answer(answer.Outcome == DiagnosticModel.Said.Incomplete ? "Starved" : "NoMatch", answer.Position, answer.Message ?? "");
		}
	}
}
