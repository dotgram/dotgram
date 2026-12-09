namespace LayoutProbe;

static class ToyRun
{
	public static int Run(string here)
	{
		var grammar = File.ReadAllText(Path.Combine(here, "Toy.gram"));
		var members = """
			public static string[]? Run(string text, Toy context)
			{
				var match = TryParseDoc(text, context);

				return match.IsSuccess ? match.Value : null;
			}
			""";

		var bad = 0;

		foreach (var reading in Reading.All)
		{
			var compiled = Compiled.Of(grammar, "ToyGrammar", members, reading);
			var run      = compiled.Method<Func<string, Toy, string[]?>>("Run");

			foreach (var one in compiled.Told)
				Console.WriteLine($"  [{reading}] {one}");

			foreach (var (text, expected) in new (string, string?)[]
			{
				("ab\n", "w:ab"),
				("(ab)\n", "g:ab"),
				("([ab])\nab\n", "g:[ab],w:ab"),
				// A group that fails after its push: the word alternative must see depth 0 again.
				("(ab\ncd\n", "w:(ab,w:cd"),
				("([ab)\ncd\n", "w:([ab)?"),
				("([ab\n(cd)\n", "w:([ab,g:cd"),
			})
			{
				var toy    = new Toy();
				var values = run(text, toy);
				var got    = values is null ? null : string.Join(",", values);
				var ok     = (expected is not null && expected.EndsWith('?')) || got == expected;

				ok &= toy.Depth == 0 && toy.Open == 0;

				if (!ok)
					bad++;

				Console.WriteLine($"{(ok ? "ok  " : "BAD ")} [{reading}] {text.Replace("\n", "\\n")} -> {got ?? "(refused)"}  depth {toy.Depth} open {toy.Open} pushes {toy.Pushes} leaves {toy.Leaves} aborts {toy.Aborts}");
			}
		}

		return bad == 0 ? 0 : 1;
	}
}
