using System;
using System.IO;
using System.Reflection;
using System.Text;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>The message probe's: what every pinned EL refusal says in this build, written where PROBE_OUT says.</summary>
public sealed class ProbePinnedMessagesTests
{
	[Fact]
	public void Write()
	{
		if (Environment.GetEnvironmentVariable("PROBE_OUT") is not { } folder)
			return;

		var said = new StringBuilder();

		foreach (var (type, name) in new[] { (typeof(ExpressionParserTests), "A_refusal_says_what_the_grammar_wrote"), (typeof(MemberInitializerTests), "A_value_cut_short_after_a_member_wants_an_expression") })
			foreach (var data in type.GetMethod(name)!.GetCustomAttributes<InlineDataAttribute>())
			{
				var text  = (string)data.Data[0]!;
				var match = type == typeof(MemberInitializerTests) ? Both.TryParse(text, typeof(MemberInitializerTests).Assembly) : Both.TryParse(text);

				said.Append(name).Append(" | ").Append(text.Replace("\n", "\\n")).Append(" | ").Append(match.IsSuccess ? "accepted" : match.Outcome + " at " + match.Position + ": " + match.Error).Append('\n');
			}

		File.WriteAllText(Path.Combine(folder, "el-pins.txt"), said.ToString());
	}
}
