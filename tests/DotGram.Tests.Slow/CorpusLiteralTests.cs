using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using DotGram.Benchmarks;
using DotGram.Sql;
using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;
using DotGram.Sql.TransactSql;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every constant written as quoted text in somebody else's SQL, printed back exactly: for each literal of a located
/// reading of the ScriptDom corpus (T-SQL) and of PostgreSQL's regression suite and dump, the same dialect's writer
/// prints the literal so that the text it was read from ends with it — a string, a binary and a bit string equal to it,
/// introducer and <c>UESCAPE</c> aside.
/// </summary>
/// <remarks>
/// A literal keeps its value in <c>Text</c> and how it was written in <c>Spelling</c>. The corpus round trips compare a
/// tree with the reparse of what the writer printed, so they see a spelling the writer changed, but not whether what it
/// printed is the text the literal was read from. This does. <c>DOTGRAM_LITERAL_REPORT</c>, a path, appends each
/// corpus's counts to that file.
/// </remarks>
public sealed class CorpusLiteralTests
{
	static string Root(string corpus, [System.Runtime.CompilerServices.CallerFilePath] string here = "")
	{
		return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "Corpus", corpus));
	}

	[Fact]
	public void Every_literal_of_the_ScriptDom_corpus_prints_as_it_was_written()
	{
		var root = Root("ScriptDom");

		if (!Directory.Exists(root))
			return;

		var tally = new Tally("ScriptDom");

		foreach (var statement in CorpusRoundTrip.Statements(root))
		{
			if (TransactSqlParser.Located.TryParseSql(statement) is { IsSuccess: true } read)
			{
				foreach (var one in read.Value)
					tally.Check(statement, one, TransactSqlWriter.Write, transactSql: true);
			}
		}

		tally.Hold();
	}

	[Fact]
	public void Every_literal_of_the_PostgreSQL_corpus_prints_as_it_was_written()
	{
		var tally = new Tally("PostgreSQL");
		var found = false;

		foreach (var corpus in new[] { Root(Path.Combine("PostgreSql", "sql")), Root(Path.Combine("PostgreSql", "dump")) })
		{
			if (!Directory.Exists(corpus))
				continue;

			found = true;

			foreach (var file in Directory.GetFiles(corpus, "*.sql", SearchOption.AllDirectories).OrderBy(static one => one, StringComparer.Ordinal))
			{
				foreach (var statement in PgCorpus.CutScript(File.ReadAllText(file)).Statements)
				{
					if (!statement.HasVariable && PostgreSqlParser.Located.TryParseSql(statement.Text) is { IsSuccess: true } read)
					{
						foreach (var one in read.Value)
							tally.Check(statement.Text, one, PostgreSqlWriter.Write, transactSql: false);
					}
				}
			}
		}

		if (found)
			tally.Hold();
	}

	/// <summary>The literals of one corpus checked, those printed exactly, and the first of the others.</summary>
	sealed class Tally(string corpus)
	{
		public int Checked;
		public int Exact;

		readonly List<string> faults = [];

		/// <summary>A <c>UESCAPE</c> clause after a Unicode string, which the writer prints in a form of its own.</summary>
		static readonly Regex Uescape = new(@"\s*UESCAPE\s*E?'.'\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>
		/// The one span known to be wider than its literal: T-SQL's <c>TIMESTAMP = 0x…</c> of WRITETEXT and UPDATETEXT, whose
		/// rule hands the binary back as its value and so gives it the rule's span, the key word with it.
		/// </summary>
		static readonly Regex TextStamp = new(@"\ATIMESTAMP\s*=\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>Literals whose span was the wider one above, checked from the literal's first character.</summary>
		public int Widened;

		public void Check(string source, ISqlNode tree, Func<ISqlNode, string> write, bool transactSql)
		{
			SqlWalker.Walk(tree, node =>
			{
				if (node is LiteralValue literal and (LiteralValue.String or LiteralValue.Binary or LiteralValue.BitString or LiteralValue.DateTime or LiteralValue.Interval or LiteralValue.Typed)
					&& literal.Span.IsKnown)
				{
					Checked++;

					var read = source.Substring(literal.Span.At, literal.Span.Length);

					if (transactSql && literal is LiteralValue.Binary && TextStamp.Match(read) is { Success: true } stamp)
					{
						read = read.Substring(stamp.Length);
						Widened++;
					}

					string printed;

					try
					{
						printed = write(literal);
					}
					catch (Exception failure)
					{
						Fault(read, "the writer threw " + failure.GetType().Name + ": " + failure.Message);

						return true;
					}

					var written = Written(literal, transactSql);
					var exact   = literal is LiteralValue.String or LiteralValue.Binary or LiteralValue.BitString
						? Uescape.Replace(read, "") == Uescape.Replace(printed, "") && Uescape.Replace(read, "") == written
						: read.EndsWith(written, StringComparison.Ordinal) || literal is LiteralValue.Interval && read.Contains(written, StringComparison.Ordinal);

					if (exact && printed.Contains(written, StringComparison.Ordinal))
						Exact++;
					else
						Fault(read, $"printed as `{printed}`, written `{written}`");
				}

				return true;
			});
		}

		/// <summary>What the literal says it was written as: its spelling, or the dialect's own form of its value.</summary>
		static string Written(LiteralValue literal, bool transactSql)
		{
			return literal switch
			{
				LiteralValue.String text  => text.Spelling?.Written ?? (text.National ? "N" : "") + Quote(text.Text),
				LiteralValue.Binary hex   => hex.Spelling?.Written ?? (transactSql ? "0x" + hex.Text : "X'" + hex.Text + "'"),
				LiteralValue.BitString b  => b.Spelling?.Written ?? (b.Hexadecimal ? "X'" : "B'") + b.Text + "'",
				LiteralValue.DateTime d   => d.Spelling?.Written ?? Quote(d.Text),
				LiteralValue.Interval i   => i.Spelling?.Written ?? Quote(i.Text),
				LiteralValue.Typed t      => t.Spelling?.Written ?? Quote(t.Text),
				_                         => throw new ArgumentOutOfRangeException(nameof(literal)),
			};
		}

		static string Quote(string value)
		{
			return "'" + value.Replace("'", "''") + "'";
		}

		void Fault(string read, string why)
		{
			if (faults.Count < 20)
				faults.Add($"`{read}`: {why}");
		}

		/// <summary>Every literal exact, and the counts written where <c>DOTGRAM_LITERAL_REPORT</c> asks.</summary>
		public void Hold()
		{
			if (Environment.GetEnvironmentVariable("DOTGRAM_LITERAL_REPORT") is { Length: > 0 } report)
				File.AppendAllText(report, $"{corpus}: {Checked} literals checked, {Exact} printed exactly, {Widened} of them read from a span wider than the literal{Environment.NewLine}");

			Assert.True(Checked > 0, $"{corpus}: no literal was checked");
			Assert.True(Exact == Checked, $"{corpus}: {Checked - Exact} of {Checked} literals were not printed as written:\n" + string.Join("\n", faults));
		}
	}
}
