using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DotGram.ModeDiff;

/// <summary>One input's three answers.</summary>
/// <param name="Model">The model's answer, or null where it cannot read the input.</param>
/// <param name="Note">Why the model cannot read it, or what it assumed to.</param>
sealed record Row(Input Input, Answer Tokens, Answer Characters, Answer? Model, string Note);

/// <summary>The table of each subject, and the summary over them.</summary>
static class Report
{
	const int Longest = 600;

	public static void Table(string path, string subject, IReadOnlyList<Row> rows)
	{
		using var output = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };

		output.WriteLine(
			"subject\tid\tclass\tmachine≠model\tlexical outcome\tlexical position\tlexical message\t" +
			"characters outcome\tcharacters position\tcharacters message\tmodel outcome\tmodel position\tmodel message\tnote");

		foreach (var row in rows)
			output.WriteLine(string.Join('\t',
				subject,
				Escape(row.Input.ID),
				Classes.Of(row.Tokens, row.Characters),
				Classes.Disagrees(row.Characters, row.Model) ? "yes" : "",
				Columns(row.Tokens),
				Columns(row.Characters),
				row.Model is null ? (row.Characters == Answer.Excluded ? "\t\t" : "model cannot read\t\t") : Columns(row.Model),
				Escape(Apart(row) ?? row.Note)));
	}

	public static void Summary(string path, string header, IReadOnlyList<(string Subject, IReadOnlyList<Row> Rows)> subjects)
	{
		var text = new StringBuilder();

		text.Append(header).Append("\n\n");
		text.Append("class\t").Append(string.Join('\t', subjects.Select(static one => one.Subject))).Append('\n');

		Line("inputs", static _ => true);

		foreach (var one in Classes.All)
			Line(one, row => Classes.Of(row.Tokens, row.Characters) == one);

		Line("different: one accepts, one refuses", static row => Classes.Of(row.Tokens, row.Characters) == Classes.Different && row.Tokens.IsSuccess != row.Characters.IsSuccess);
		Line("different: both accept, other value", static row => Classes.Of(row.Tokens, row.Characters) == Classes.Different && row.Tokens.IsSuccess && row.Characters.IsSuccess);
		Line(Classes.MachineNotModel, static row => Classes.Disagrees(row.Characters, row.Model));
		Line("model cannot read", static row => row.Model is null && row.Characters != Answer.Excluded);
		Line("loses words", static row => Classes.LosesWords(row.Tokens, row.Characters));
		Line("loses words, model agrees", static row => Classes.LosesWords(row.Tokens, row.Characters) && Classes.Agrees(row.Characters, row.Model));
		Line("loses words, model does not", static row => Classes.LosesWords(row.Tokens, row.Characters) && !Classes.Agrees(row.Characters, row.Model));
		Line("moves earlier", static row => Classes.MovesEarlier(row.Tokens, row.Characters));
		Line("moves earlier, model agrees", static row => Classes.MovesEarlier(row.Tokens, row.Characters) && Classes.Agrees(row.Characters, row.Model));
		Line("moves earlier, model does not", static row => Classes.MovesEarlier(row.Tokens, row.Characters) && !Classes.Agrees(row.Characters, row.Model));

		foreach (var (subject, rows) in subjects)
		{
			foreach (var one in Classes.All.Skip(1).Append(Classes.MachineNotModel))
			{
				var examples = rows
					.Where(row => one == Classes.MachineNotModel ? Classes.Disagrees(row.Characters, row.Model) : Classes.Of(row.Tokens, row.Characters) == one)
					.OrderBy(static row => row.Input.Text.Length)
					.ThenBy(static row => row.Input.ID, StringComparer.Ordinal)
					.Take(3)
					.ToList();

				if (examples.Count == 0)
					continue;

				text.Append(CultureInfo.InvariantCulture, $"\n## {subject}: {one}\n");

				foreach (var row in examples)
				{
					text.Append(CultureInfo.InvariantCulture, $"{Shortened(row.Input.ID)}  input `{Shortened(Escape(row.Input.Text))}`\n");
					text.Append("  lexical    ").Append(Said(row.Tokens)).Append('\n');
					text.Append("  characters ").Append(Said(row.Characters)).Append('\n');
					text.Append("  model      ").Append(row.Model is null ? "cannot read" : Said(row.Model)).Append('\n');

					if (Apart(row) is { } apart)
						text.Append("  ").Append(Escape(apart)).Append('\n');
				}
			}
		}

		File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));

		void Line(string name, Func<Row,bool> counted)
		{
			text.Append(name);

			foreach (var (_, rows) in subjects)
				text.Append(CultureInfo.InvariantCulture, $"\t{rows.Count(counted)}");

			text.Append('\n');
		}
	}

	/// <summary>Where the two values of an input both modes accept part, or null where they do not.</summary>
	static string? Apart(Row row)
	{
		if (!row.Tokens.IsSuccess || !row.Characters.IsSuccess || row.Tokens == row.Characters)
			return null;

		var (tokens, characters) = (row.Tokens.Message, row.Characters.Message);
		var at = 0;

		while (at < tokens.Length && at < characters.Length && tokens[at] == characters[at])
			at++;

		var from = Math.Max(0, at - 80);

		return $"values part at {at}: over tokens …{tokens[from..Math.Min(tokens.Length, at + 80)]}… over characters …{characters[from..Math.Min(characters.Length, at + 80)]}…";
	}

	static string Said(Answer answer)
	{
		return answer.IsSuccess ? "ok" : $"{answer.Outcome}@{answer.Position} {Shortened(Escape(answer.Message))}";
	}

	static string Columns(Answer answer)
	{
		// A stack is what a throw is reported for, so it is written whole.
		var message = Escape(answer.Message);

		return string.Join('\t', answer.Outcome, answer.Position.ToString(CultureInfo.InvariantCulture), answer.Outcome == "Threw" ? message : Shortened(message));
	}

	static string Shortened(string text)
	{
		return text.Length <= Longest ? text : text[..Longest] + "…";
	}

	static string Escape(string text)
	{
		return text
			.Replace("\\", "\\\\", StringComparison.Ordinal)
			.Replace("\n", "\\n", StringComparison.Ordinal)
			.Replace("\r", "\\r", StringComparison.Ordinal)
			.Replace("\t", "\\t", StringComparison.Ordinal);
	}
}
