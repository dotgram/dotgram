using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

namespace Lab;

/// <summary>A grammar read as far as its normalized graph: the first four stages, and nothing emitted.</summary>
static class Norm
{
	public sealed record Result(RecognitionGraph? Graph, IReadOnlyList<GramDiagnostic> Diagnostics, string? Threw)
	{
		public bool SyntaxErrors => Diagnostics.Any(static d => d.Severity == GramSeverity.Error && (d.Id.StartsWith("GRAM1", StringComparison.Ordinal) || d.Id.StartsWith("GRAM2", StringComparison.Ordinal)));

		public bool Errors => Diagnostics.Any(static d => d.Severity == GramSeverity.Error);
	}

	public static Result Of(string text)
	{
		try
		{
			var language = new CSharpLanguage(PermissiveSymbolResolver.Instance, RoslynCSharpScanner.Instance);
			var parsed   = GramCompiler.Read(language, text, null, null);
			var all      = new List<GramDiagnostic>(parsed.Diagnostics);

			if (all.Any(static d => d.Severity == GramSeverity.Error))
				return new Result(null, all, null);

			var model = GrammarBinder.BindIn(parsed.File, language, text.Length);

			all.AddRange(model.Diagnostics);

			var graph = GrammarNormalizer.NormalizeIn(model, language, settle: false);

			all.AddRange(graph.Diagnostics);

			return new Result(graph, all, null);
		}
		catch (Exception e)
		{
			return new Result(null, [], e.GetType().Name + ": " + e.Message.Split('\n')[0]);
		}
	}

	/// <summary>Whether a rule is the standard library's (or a specialization of one of its rules).</summary>
	public static bool IsStd(RuleSymbol rule)
	{
		for (var ns = rule.Namespace; ns is not null; ns = ns.Parent)
			if (ns is { Name: StandardLibrary.Name, IsRoot: true })
				return true;

		return false;
	}
}

static class NormDump
{
	public static int Run(string[] args)
	{
		var repo    = args[0];
		var buckets = args.Length > 1 ? args[1].Split(',') : null;
		var filter  = args.Length > 2 ? args[2] : null;
		var seen    = new HashSet<string>();

		foreach (var source in Sources.All(repo, tests: buckets?.Contains("tests") ?? false, harness: buckets?.Contains("harness") ?? false))
		{
			if (buckets is not null && !buckets.Contains(source.Bucket))
				continue;

			if (filter is not null && !source.Name.Contains(filter, StringComparison.Ordinal))
				continue;

			if (!seen.Add(source.Text))
				continue;

			var result = Norm.Of(source.Text);

			Console.WriteLine($"##### [{source.Bucket}] {source.Name}{(result.Threw is { } threw ? "  THREW " + threw : result.Graph is null ? "  (no graph)" : result.Errors ? "  (errors)" : "")}");

			if (result.Graph is not { } graph)
			{
				foreach (var d in result.Diagnostics.Where(static d => d.Severity == GramSeverity.Error).Take(2))
					Console.WriteLine($"#   {d.Id}: {d.Message.Split('\n')[0]}");

				continue;
			}

			foreach (var rule in graph.Rules)
				if (graph.Bodies.TryGetValue(rule, out var body))
					Console.WriteLine($"{(Norm.IsStd(rule) ? "Std." : "")}{rule.Name} = {body}");
		}

		return 0;
	}
}
