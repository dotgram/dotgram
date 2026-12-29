using System;
using System.IO;
using System.Reflection;
using System.Text;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>The message probe's: what every pinned QL refusal says in this build, written where PROBE_OUT says.</summary>
public sealed class ProbePinnedMessagesTests
{
	[Fact]
	public void Write()
	{
		if (Environment.GetEnvironmentVariable("PROBE_OUT") is not { } folder)
			return;

		var said  = new StringBuilder();
		var read  = typeof(ParseTests).GetMethod("Refused", BindingFlags.NonPublic | BindingFlags.Static)!;

		foreach (var name in new[] { "ASyntaxErrorSaysWhatWasExpectedInTheLanguagesWords", "ASyntaxErrorSaysWhere" })
			foreach (var data in typeof(ParseTests).GetMethod(name)!.GetCustomAttributes<InlineDataAttribute>())
			{
				var text  = (string)data.Data[0]!;
				var error = (QueryError)read.Invoke(null, [text, null])!;

				said.Append(name).Append(" | ").Append(text.Replace("\n", "\\n")).Append(" | ").Append(error.Position).Append(": ").Append(error.Message).Append('\n');
			}

		File.WriteAllText(Path.Combine(folder, "ql-pins.txt"), said.ToString());
	}
}
