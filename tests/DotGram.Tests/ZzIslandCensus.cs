using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Scratch census for the regular-islands design, never committed to main: for every grammar of the corpus, every
/// repetition GRAM4052 tells and every unbounded repetition over characters, whether it is a regular island (a set of
/// strings nobody looks inside) and, where it is, its body written out for the model to build automata from.
/// </summary>
public sealed class ZzIslandCensus
{
	static string Out => Environment.GetEnvironmentVariable("ISLAND_OUT") ?? "/ramdisk/tmp/regular-islands/census";

	static IEnumerable<(string Source, string Text, bool Hooked)> Sources()
	{
		const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;

		foreach (var one in (string[])typeof(ReentryHarnessTests).GetField("Named", Hidden)!.GetValue(null)!)
			yield return ("harness-named", one + "\nparse T", true);

		foreach (var one in (IEnumerable<string>)typeof(ReentryHarnessTests).GetMethod("Enumerated", Hidden)!.Invoke(null, null)!)
			yield return ("harness-enumerated", one + "\nparse T", true);

		foreach (var one in (IEnumerable<string>)typeof(ReentryHarnessTests).GetMethod("WrittenGrammars", Hidden)!.Invoke(null, [true])!)
			yield return ("harness-written", one + "\nparse T", true);

		var raw  = new Regex("\"\"\"\\r?\\n(.*?)\\r?\\n\\s*\"\"\"", RegexOptions.Singleline);
		var hook = new Regex(@"@[A-Z]\w*\s*&");

		if (Directory.Exists("/work/docs/dotgram/reviews/0.4.0-triage"))
			foreach (var file in Directory.EnumerateFiles("/work/docs/dotgram/reviews/0.4.0-triage", "*.cs", SearchOption.AllDirectories))
				foreach (Match m in raw.Matches(File.ReadAllText(file)))
					yield return ("triage", m.Groups[1].Value, true);

		var root = SourceRoot.Directory;

		foreach (var dir in new[] { root, "/work/repos/SchematicFormula/src", "/work/repos/AspectGenerator/Source/FilterV2", "/work/repos/engineering-lab/src/Lab.Jq" })
		{
			if (!Directory.Exists(dir))
				continue;

			foreach (var file in Directory.EnumerateFiles(dir, "*.gram", SearchOption.AllDirectories))
				if (!file.Contains("/.build/") && !file.Contains("/obj/") && !file.Contains("/bin/"))
					yield return ("gram:" + (dir == root ? Path.GetRelativePath(root, file).Split('/')[0] + "/" + Path.GetFileName(file) : Path.GetFileName(dir) + "/" + Path.GetFileName(file)), File.ReadAllText(file), true);
		}

		foreach (var sub in new[] { "tests", "examples", "src" })
			foreach (var file in Directory.EnumerateFiles(Path.Combine(root, sub), "*.cs", SearchOption.AllDirectories))
			{
				if (file.Contains("ZzIsland") || file.Contains("/obj/") || file.Contains("/bin/"))
					continue;

				foreach (Match m in raw.Matches(File.ReadAllText(file)))
					yield return (sub + "-cs", m.Groups[1].Value, hook.IsMatch(m.Groups[1].Value));
			}

		var plain = new Regex("\"((?:[^\"\\\\\\n]|\\\\.)*)\"");

		const string Digits = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))\n";

		foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories))
		{
			if (file.Contains("ZzIsland") || file.Contains("/obj/") || file.Contains("/bin/"))
				continue;

			foreach (var line in File.ReadAllLines(file))
			{
				var digits = line.Contains("Digits + \"", StringComparison.Ordinal);

				foreach (Match m in plain.Matches(line))
				{
					var text = m.Groups[1].Value.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");

					if (text.Contains('\n') && text.Contains('='))
						yield return ("tests-strings", digits ? Digits + text : text, hook.IsMatch(text));
				}
			}
		}

		var fence = new Regex("```dotgram\\r?\\n(.*?)```", RegexOptions.Singleline);

		foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories))
			foreach (Match m in fence.Matches(File.ReadAllText(file)))
				yield return ("docs", m.Groups[1].Value, true);
	}

	/// <summary>Why a node keeps a repetition from being an island, or null where it is one; and the body written for the model.</summary>
	sealed class Walker(RecognitionGraph graph, bool kinds)
	{
		public string? Why => _why.Count == 0 ? null : string.Join("+", _why.OrderBy(static w => w, StringComparer.Ordinal));
		readonly SortedSet<string> _why = new(StringComparer.Ordinal);
		readonly HashSet<RuleSymbol> _open = [];
		int _size;

		void No(string why)
		{
			_why.Add(why);
		}

		public string Write(Node node)
		{
			if (++_size > 4000)
			{
				No("size");
				return "";
			}

			switch (node)
			{
				case Node.Empty:
					return "{\"t\":\"eps\"}";
				case Node.Glue:
					return "{\"t\":\"eps\"}";
				case Node.Element e:
					if (e.References.Count > 0)
						No("element-predicate");
					return "{\"t\":\"set\",\"neg\":" + (e.IsNegated ? "true" : "false") + ",\"r\":[" +
						string.Join(",", e.Ranges.Select(static r => $"[{(int)r.From},{(int)r.To}]")) + "],\"cat\":[" +
						string.Join(",", e.Categories.Select(static c => "\"" + c + "\"")) + "]}";
				case Node.Literal l:
					return "{\"t\":\"lit\",\"s\":[" + string.Join(",", l.Text.Select(static c => ((int)c).ToString())) + "],\"i\":" + (l.IgnoreCase ? "true" : "false") + "}";
				case Node.Sequence s:
					return "{\"t\":\"seq\",\"x\":[" + string.Join(",", s.Nodes.Select(Write)) + "]}";
				case Node.Choice { Selection: not null }:
					No("switch");
					return "";
				case Node.Choice c:
					return "{\"t\":\"alt\",\"x\":[" + string.Join(",", c.Nodes.Select(Write)) + "]}";
				case Node.Repeat r:
					return "{\"t\":\"rep\",\"lo\":" + r.Min + ",\"hi\":" + (r.Max?.ToString() ?? "null") + ",\"x\":" + Write(r.Body) + "}";
				case Node.Atomic a:
					return "{\"t\":\"atomic\",\"x\":" + Write(a.Body) + "}";
				case Node.Lookahead k:
					No("look");
					Write(k.Body);
					return "{\"t\":\"look\"}";
				case Node.Behind:
					No("look");
					return "{\"t\":\"look\"}";
				case Node.Reading:
					No("reading");
					return "";
				case Node.Capture c:
					No("capture");
					return Write(c.Body);
				case Node.Bind:
				case Node.Same:
					No("binding");
					return "";
				case Node.Marked k:
					No("mark");
					return Write(k.Body);
				case Node.Counted:
					No("counted");
					return "";
				case Node.Condition:
				case Node.Guard:
					No("guard");
					return "";
				case Node.Construct k:
					No("construct");
					return Write(k.Body);
				case Node.External:
					No("recognizer");
					return "";
				case Node.Call(var rule, _):
					if (kinds)
					{
						No("kinds");
						return "";
					}
					if (graph.Recursive.Contains(rule))
					{
						No("recursive");
						return "";
					}
					if (graph.Lifted.ContainsKey(rule))
					{
						No("recover");
						return "";
					}
					if (!graph.Bodies.TryGetValue(rule, out var body))
					{
						No("builtin:" + rule.Name);
						return "";
					}
					if (!_open.Add(rule))
					{
						No("recursive");
						return "";
					}
					var written = Write(body);
					_open.Remove(rule);
					return written;
				default:
					No("other:" + node.GetType().Name);
					return "";
			}
		}
	}

	/// <summary>The shipped grammars whose hosts cut them in two (Lexical = true), and their test copies.</summary>
	static bool Lexical(string source)
	{
		return source.StartsWith("gram:", StringComparison.Ordinal) &&
			new[] { "Sql", "PostgreSql", "TransactSql", "QueryLanguage", "ExpressionLanguage", "Expression" }.Any(name => source.Contains("/" + name, StringComparison.Ordinal));
	}

	static bool UsesContext(RecognitionGraph graph)
	{
		if (graph.Context is null)
			return false;

		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.External { UsesContext: true } ||
					node is Node.Guard g && g.Text.Contains("context", StringComparison.Ordinal) ||
					node is Node.Construct { How: Construction.Expression { Text: var t } } && t.Contains("context", StringComparison.Ordinal))
					return true;

		return false;
	}

	[Fact]
	public void Census()
	{
		Directory.CreateDirectory(Out);

		var seen    = new HashSet<string>(StringComparer.Ordinal);
		var told    = new StringBuilder();
		var loops   = new StringBuilder();
		var summary = new StringBuilder("source\tgrammars\tcompiled\twith4052\tlexical\tcontext\n");
		var tally   = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
		RecognitionGraph? graph = null;
		LexicalSplit? split = null;

		ExponentialRepetition.CensusSeen = (g, s) => { graph = g; split = s; };

		try
		{
			foreach (var (source, text, hooked) in Sources())
			{
				if (!seen.Add(text))
					continue;

				var bucket = source.StartsWith("gram:", StringComparison.Ordinal) ? "gram" : source;

				bucket += hooked ? "" : " (no hook)";

				if (!tally.TryGetValue(bucket, out var t))
					tally[bucket] = t = new int[5];

				t[0]++;
				graph = null;
				split = null;

				try
				{
					GramCompiler.Compile(text, new GramCompilerOptions
					{
						ClassName      = "Grammar",
						SymbolResolver = PermissiveSymbolResolver.Instance,
						CSharpScanner  = RoslynCSharpScanner.Instance,
						Lexical        = Lexical(source),
					});
				}
				catch (Exception)
				{
					continue;
				}

				if (graph is null)
					continue;

				t[1]++;

				var over    = split?.Syntax ?? graph;
				var kinds   = split is not null;
				var context = UsesContext(graph);

				if (kinds)
					t[3]++;

				if (context)
					t[4]++;

				var found = ExponentialRepetition.Check(graph, split).Found;

				if (found.Count > 0)
					t[2]++;

				var id   = source + "#" + seen.Count;
				var name = source.StartsWith("gram:", StringComparison.Ordinal) ? source : id;

				foreach (var one in found)
				{
					var walker  = new Walker(over, kinds);
					var written = walker.Write(one.Loop);

					told.Append(bucket).Append('\t').Append(name).Append('\t').Append(one.Rule.Name).Append('\t')
						.Append(context ? "context" : "-").Append('\t').Append(walker.Why ?? "island").Append('\t')
						.Append(one.Loop.ToString().Replace('\t', ' ').Replace('\n', ' ')).Append('\t').Append(one.Witness.Replace('\t', ' ').Replace('\n', ' ')).Append('\t')
						.Append(written).Append('\n');
				}

				// Every unbounded repetition over characters, in the rules as the graph holds them.
				if (!kinds)
					foreach (var (rule, body) in over.Bodies)
					{
						if (rule.IsBuiltIn)
							continue;

						foreach (var node in NodeWalk.Descendants(body))
							if (node is Node.Repeat { Max: null } repeat)
							{
								var walker  = new Walker(over, kinds);
								var written = walker.Write(repeat);

								loops.Append(bucket).Append('\t').Append(name).Append('\t').Append(rule.Name).Append('\t')
									.Append(context ? "context" : "-").Append('\t').Append(walker.Why ?? "island").Append('\t')
									.Append(written).Append('\n');
							}
					}
			}
		}
		finally
		{
			ExponentialRepetition.CensusSeen = null;
		}

		foreach (var (k, v) in tally)
			summary.Append(k).Append('\t').Append(string.Join("\t", v)).Append('\n');

		File.WriteAllText(Path.Combine(Out, "summary.tsv"), summary.ToString());
		File.WriteAllText(Path.Combine(Out, "told.tsv"), told.ToString());
		File.WriteAllText(Path.Combine(Out, "loops.tsv"), loops.ToString());
	}
}
