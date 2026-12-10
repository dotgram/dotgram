using System.Globalization;

namespace MemoModel;

/// <summary>
/// The gate of the memo's first slice over characters: the model held to the parser the generator writes,
/// the families that tell each ingredient of a key, and the generators aimed at them.
/// </summary>
static partial class C0Gate
{
	/// <summary>
	/// Everything runs on a thread with a deep stack: the reference reads by continuations, and a reading of a few
	/// hundred thousand steps nests as deep.
	/// </summary>
	public static int Run(string[] args)
	{
		var result = 0;
		var thread = new Thread(() => result = Dispatch(args), 1 << 30);

		thread.Start();
		thread.Join();

		return result;
	}

	static int Dispatch(string[] args)
	{
		switch (args.Length > 1 ? args[1] : "")
		{
			case "critic":
				return Critic(args);

			// c0 gram "<rules>"                    the grammar as the generator reads it
			case "gram":
				Console.Write(args[2].StartsWith("inline:", StringComparison.Ordinal) ? C0Convert.ToGramInline(C0Text.Parse(args[2][7..]), find: true) : C0Convert.ToGram(C0Text.Parse(args[2]), find: true));

				return 0;

			// c0 try "<rules>" <input>…             every reading of the model and of the generator's parsers, side by side
			case "try":
				return Try(args[2], args.Skip(3).ToArray());

			// c0 real <seed> <grammars> <inputs> <workers> [profile]
			case "real":
				return Real(args);

			case "real-worker":
				return RealWorker(args);

			case "hunt":
				return Hunt(args);

			case "families":
				return FamiliesRun(args);

			case "which":
				return Which(args);

			case "frozen":
				return Frozen(args);

			case "variants":
				return VariantsRun(args);

			case "ladder":
				return Ladder(args);

			case "doors":
				return Doors(args);

			case "told":
				return Told(args);

			case "caps":
				return Caps(args);

			case "arming":
				return Arming(args);

			case "honest":
				return Honest(args);

			default:
				Console.Error.WriteLine("usage: c0 gram|try|real …");

				return 2;
		}
	}

	static int Try(string rules, string[] inputs)
	{
		// "lift:<rules>" makes rules of the choices and repeated parts first; "inline:<rules>" writes the grammar for
		// the generator with its choices in place, nothing built (the only form a rule with strengths has).
		var inline = rules.StartsWith("inline:", StringComparison.Ordinal);
		var g      = C0Text.Parse(rules.StartsWith("lift:", StringComparison.Ordinal) ? rules[5..] : inline ? rules[7..] : rules);

		if (rules.StartsWith("lift:", StringComparison.Ordinal))
			g = C0Lift.Lift(g);

		var reals = C0Farm.Build([g], find: true, out var context, inline: inline);
		var real  = reals[0];

		Console.WriteLine(C0Text.Show(g));
		Console.WriteLine($"generator: methods {(real.RefusedMethods ?? "ok")}; engine {(real.RefusedEngine ?? "ok")}; notes {real.Notes}");

		foreach (var input in inputs)
		{
			var text      = input == "-" ? "" : input;
			var reference = new Reference(g, text, 20_000_000).Parse();
			var plain     = new Machine(g, text, armed: false, 200_000_000).Parse();
			var armed     = new Machine(g, text, armed: true, 200_000_000).Parse();

			Console.WriteLine($"'{text}'");
			Console.WriteLine("  reference: " + reference.Answer + string.Create(CultureInfo.InvariantCulture, $"  [{reference.Steps} steps]"));
			Console.WriteLine("  plain:     " + plain.Answer + string.Create(CultureInfo.InvariantCulture, $"  [{plain.Steps} steps]"));
			Console.WriteLine("  armed:     " + armed.Answer + string.Create(CultureInfo.InvariantCulture, $"  [{armed.Steps} steps, {armed.Cells} cells, {armed.Ends} ends, {armed.Marks} marks]"));

			if (real.ParseMethods != null)
				Console.WriteLine("  methods:   " + real.ParseMethods(text) + "   find: " + real.FindMethods!(text));

			if (real.ParseEngine != null)
				Console.WriteLine("  engine:    " + real.ParseEngine(text) + "   find: " + real.FindEngine!(text));

			if (real.ParseFourth != null)
				Console.WriteLine("  fourth:    " + real.ParseFourth(text) + "   find: " + real.FindFourth!(text));
		}

		context?.Unload();

		return 0;
	}
}
