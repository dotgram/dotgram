using System.Globalization;

namespace MemoModel;

/// <summary>
/// One way an ingredient of a key can be wrong: taken away whole (the control of its family), or there and subtly
/// wrong: a coarser key, an off-by-one, the right bit in the wrong scope.
/// </summary>
sealed record Variant(string Name, string Of, string Kind, string What);

static partial class C0Gate
{
	static readonly Variant[] Variants =
	[
		new("eager",                "complete",   "whole",      "a list is called complete as soon as it has an answer"),
		new("eagergrowth",          "complete",   "off by one", "a list is called complete one event early: where its maker is served what another reading added"),
		new("nogrowth",             "growth",     "whole",      "a call that is making the list is not served what another reading of the entry added"),
		new("nogrowthreturn",       "growth",     "scope",      "the same, only where the maker returns"),
		new("nogrowthend",          "growth",     "scope",      "the same, only where the maker is exhausted"),
		new("nolook",               "look",       "whole",      "no class for what is read inside a look"),
		new("nolookplace",          "look",       "scope",      "the look's class in the cells' keys and not in the marks nothing came through"),
		new("markinnegative",       "ran-out",    "whole",      "the mark of input that ran out is written inside a negative look too"),
		new("nonegclass",           "negative",   "whole",      "no class of its own for what is read inside a negative look (the mark of input that ran out)"),
		new("neginner",             "negative",   "scope",      "the negative class read from the innermost look alone, not from every look around"),
		new("nokappa",              "count",      "whole",      "the count state of a rule that stands is not in the cell's key"),
		new("kappacoarse",          "count",      "coarser",    "whether the rule stands, not how deep"),
		new("kappaoffbyone",        "count",      "off by one", "the count less one: the first two depths are one"),
		new("kappaself",            "count",      "scope",      "the rule's own count, not its component's"),
		new("nokappaplace",         "count-mark", "whole",      "a mark at the entry's own start does not hold the entry's count state"),
		new("kappaplacecoarse",     "count-mark", "coarser",    "it holds whether the rule stands, not how deep"),
		new("abandoncomplete",      "given-up",   "whole",      "a rule whose reading was given up is called complete"),
		new("abandoncomplete-look", "given-up",   "scope",      "the same, only where a look gave it up"),
		new("abandoncomplete-group", "given-up",  "scope",      "the same, only where a group gave it up"),
		new("abandoncomplete-turn", "given-up",   "scope",      "the same, only where a turn that stood still gave it up"),
		new("abandonmarks",         "given-up-mark", "whole",   "a place whose reading was given up is marked read"),
		new("abandonmarks-look",    "given-up-mark", "scope",   "the same, only where a look gave it up"),
		new("abandonmarks-group",   "given-up-mark", "scope",   "the same, only where a group gave it up"),
		new("abandonmarks-turn",    "given-up-mark", "scope",   "the same, only where a turn that stood still gave it up"),
		new("globalmarks",          "relative",   "whole",      "a mark that a reading came through is everybody's, not its cell's"),
		new("marksbyrule",          "relative",   "coarser",    "it is the mark of every cell of the rule from the place, whatever their count state and class"),
		new("nocountclass",         "turns",      "whole",      "the turns of the repetitions around a place are not in a mark's key"),
		new("countclassoff",        "turns",      "off by one", "counted one turn short"),
		new("countclassinner",      "turns",      "scope",      "the innermost repetition's turns alone"),
		new("countclasshead",       "turns",      "scope",      "in the key of a place inside a turn and not of the turn's head"),
		new("notaint",              "through",    "whole",      "a reading cut by a cell's own mark does not count as one that came through"),
		new("taintnotstart",        "through",    "scope",      "it counts everywhere but at the entry's own start"),
		new("noturnbit",            "turn-began", "whole",      "whether a turn began at the place is not in a mark's key"),
		new("turnbitinner",         "turn-began", "scope",      "of the innermost repetition alone"),
		new("wantedshared",         "reread",     "whole",      "the marks of a reading-again are every reading-again's"),
		new("wantedbyrule",         "reread",     "coarser",    "they are those of the rule from the place, whatever end is wanted"),
		new("wantedcoarse",         "reread-turns", "whole",    "the turns of a counted repetition are not in the key of a reading-again's mark"),
		new("wantednoturn",         "reread-turns", "scope",    "the turns are, whether a turn began here is not"),
		new("rereadfirst",          "served-value", "whole",    "a served call's value is its rule's first reading from the place, wherever that ends"),
		new("nostrength",           "strength",   "whole",      "the strength a rule is read at is not in the cell's key"),
		new("strengthcoarse",       "strength",   "coarser",    "whether the strength is 0, not which"),
		new("strengthoffbyone",     "strength",   "off by one", "an operand read one level tighter is kept as one read at the level"),
		new("strengthcaller",       "strength",   "scope",      "the strength of the rule that calls, not the one the call states"),
		new("noplacepower",         "strength",   "scope",      "the strength in the cells' keys and not in the marks nothing came through"),
		new("noceiling",            "ceiling",    "whole",      "the strength the last operand was read at is not in a mark's key"),
		new("ceilingcoarse",        "ceiling",    "coarser",    "whether there is one, not which"),
	];

	/// <summary>The profiles a variant is hunted in, one grammar after another.</summary>
	static readonly string[] SweepProfiles =
	[
		"model", "real", "model+reread", "real+hosts+standing", "model+looks+ranout", "model+strengths", "model+nullturn",
		"real+share+counted+twice", "model+strengths+share+looks", "real+looks+ranout", "model+hosts+standing+looks", "model+strengths+twice+counted",

		// Strengths with a step that can stand still (the Critic's: no profile joined the two, and the ceiling is told only there).
		"model+strengths+hosts", "real+strengths+hosts+standing",
	];

	// c0 which "<rules>" <input>…        every control and variant that answers otherwise than the design on an input
	static int Which(string[] args)
	{
		var g = C0Text.Parse(args[2]);

		foreach (var input in args.Skip(3))
		{
			var text  = input == "-" ? "" : input;
			var tells = new List<string>();

			foreach (var variant in Variants)
			{
				var how = Tells(g, text, variant.Name);

				if (how != 0)
					tells.Add(variant.Name + (how == 2 ? " (search)" : ""));
			}

			var plain = Answers(g, text, "", false);

			Console.WriteLine($"'{text}': {(plain is var (answer, design) ? (answer == design ? "" : "THE DESIGN DIFFERS; ") + answer : "the plain machine over its limit")}");
			Console.WriteLine("    told by: " + (tells.Count == 0 ? "nothing" : string.Join(", ", tells)));
		}

		return 0;
	}

	/// <summary>The first family whose own inputs tell a variant from the design, and the input.</summary>
	static (string Family, string Input)? ToldByFamily(string variant)
	{
		foreach (var family in Families)
		{
			var g = C0Text.Parse(family.Rules);

			foreach (var input in family.Inputs)
				if (Tells(g, input == "-" ? "" : input, variant) != 0)
					return (family.Name, input);
		}

		return null;
	}

	// c0 variants <seed> <readings> [name]
	//     every variant of every ingredient: the family whose own inputs tell it from the design, or else random
	//     grammars until one does, up to so many readings
	static int VariantsRun(string[] args)
	{
		var seed   = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
		var budget = args.Length > 3 ? long.Parse(args[3], CultureInfo.InvariantCulture) : 100_000;
		var only   = args.Length > 4 ? args[4] : "";
		var missed = 0;

		foreach (var variant in Variants)
		{
			if (only.Length > 0 && variant.Name != only)
				continue;

			if (ToldByFamily(variant.Name) is var (family, input))
			{
				Console.WriteLine($"| {variant.Name} | {variant.Of} | {variant.Kind} | {variant.What} | family `{family}` on `{input}` | — |");

				continue;
			}

			var readings = 0L;
			string? found = null;

			for (var index = 0; readings < budget && found == null; index++)
			{
				var profile = Profile.Named(SweepProfiles[index % SweepProfiles.Length]);
				var random  = C0Gen.Of(seed, index);
				var g       = C0Gen.Grammar(random, profile);

				for (var turn = 0; turn < 25 && found == null; turn++)
				{
					var text = C0Gen.Input(random, profile);

					readings++;

					if (Tells(g, text, variant.Name) == 0)
						continue;

					var (least, at) = Least(g, text, (one, where) => Tells(one, where, variant.Name) != 0);

					found = $"`{C0Text.Show(least)}` on `{at}` (profile {SweepProfiles[index % SweepProfiles.Length]})";
				}
			}

			if (found == null)
				missed++;

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {variant.Name} | {variant.Of} | {variant.Kind} | {variant.What} | {(found == null ? "**NOT TOLD**" : "random: " + found)} | {readings} |"));
		}

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"c0 variants seed {seed}, up to {budget} readings each: {missed} NOT TOLD"));

		return missed == 0 ? 0 : 1;
	}
}
