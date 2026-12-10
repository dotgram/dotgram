using System.Globalization;

namespace MemoModel;

/// <summary>
/// The two rules of today's parsers that their documentation says otherwise, held as they are for the engine spike,
/// each with the model of the other reading kept beside it: a turn that stood still ends its repetition with its
/// other readings not asked for (the other reading: MODEL_LEGACY=1), and the count of a rule that comes back to
/// itself is kept per rule, the rules made of a part too (the other reading: the grammar as written, "inline").
/// Whatever the owner answers is then a run again of the gate under the other switch, and nothing to design.
/// </summary>
static partial class C0Gate
{
	static readonly (string Rules, string[] Inputs)[] StoodPins =
	[
		("R0 = (@Ws | 'a')* & eof",    ["a", " a", "a a", "aa"]),
		("R0 = (@Still | 'a')* & 'b'", ["ab", "b", "aab"]),
	];

	static readonly (string Rules, string[] Inputs)[] CountPins =
	[
		("R0 = (@Still & R0 | 'a')+",       ["aa", "a", "aaa"]),
		("R0 = (@Still & R0 | 'a'){1,2}",   ["aa", "a", "aaa"]),
	];

	/// <summary>How many times a derivation enters the root rule.</summary>
	static int Levels(string derivation)
	{
		return derivation.Split(' ').Count(static one => one.StartsWith("(0@", StringComparison.Ordinal));
	}

	// c0 frozen [seed] [grammars]
	static int Frozen(string[] args)
	{
		var seed     = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
		var grammars = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 400;
		var failed   = 0;
		var was      = Semantics.Legacy;

		// Rule 1: a turn that stood still.
		{
			var parsed = StoodPins.Select(static pin => C0Text.Parse(pin.Rules)).ToArray();
			var reals  = C0Farm.Build(parsed, find: false, out var context);
			var inputs = 0;
			var main   = 0;
			var docs   = 0;

			for (var at = 0; at < parsed.Length; at++)
				foreach (var text in StoodPins[at].Inputs)
				{
					inputs++;

					var methods = new RealAnswer(reals[at].ParseMethods!(text), false, text.Length);
					var engine  = new RealAnswer(reals[at].ParseEngine!(text), false, text.Length);

					Semantics.Legacy = false;

					var asMain = new Machine(parsed[at], text, armed: false, HuntLimit).Parse();

					Semantics.Legacy = true;

					var asDocs = new Machine(parsed[at], text, armed: false, HuntLimit).Parse();

					if (methods.Accepted == asMain.Accepted && engine.Accepted == asMain.Accepted && (!asMain.Accepted || methods.Derivation == asMain.Derivation && engine.Derivation == asMain.Derivation))
						main++;

					if (methods.Accepted != asDocs.Accepted)
						docs++;
				}

			context?.Unload();

			var exact = new long[2];
			var read  = new long[2];

			foreach (var legacy in new[] { false, true })
			{
				Semantics.Legacy = legacy;

				var profile = Profile.Named("model+hosts+nullturn");

				for (var index = 0; index < grammars; index++)
				{
					var random = C0Gen.Of(seed, index);
					var g      = C0Gen.Grammar(random, profile);

					for (var turn = 0; turn < 25; turn++)
					{
						var text = C0Gen.Input(random, profile);

						foreach (var find in new[] { false, true })
						{
							if (Answers(g, text, "", find) is not var (plain, design))
								continue;

							read[legacy ? 1 : 0]++;

							if (plain == design)
								exact[legacy ? 1 : 0]++;
						}
					}
				}
			}

			Semantics.Legacy = was;

			var good = main == inputs && docs > 0 && exact[0] == read[0] && exact[1] == read[1];

			if (!good)
				failed++;

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"rule 1, a turn that stood still: the model as main reads it answers as both parsers on {main}/{inputs} pinned inputs; the documentation's reading (MODEL_LEGACY=1) parts from them on {docs}/{inputs}; the memo against the plain machine: {read[0] - exact[0]} different in {read[0]} readings as main, {read[1] - exact[1]} different in {read[1]} as documented{(good ? "" : " **FAILS**")}"));
		}

		// Rule 4: the count is kept per rule, the rules made of a part too.
		{
			var asWritten = CountPins.Select(static pin => C0Text.Parse(pin.Rules)).ToArray();
			var lifted    = asWritten.Select(C0Lift.Lift).ToArray();
			var inPlace   = C0Farm.Build(asWritten, find: true, out var context1, inline: true);
			var made      = C0Farm.Build(lifted, find: true, out var context2);
			var inputs    = 0;
			var written   = 0;
			var rules     = 0;
			var apart     = 0;

			for (var at = 0; at < asWritten.Length; at++)
				foreach (var text in CountPins[at].Inputs)
				{
					inputs++;

					var one = new Machine(asWritten[at], text, armed: false, HuntLimit).Parse();
					var two = new Machine(lifted[at], text, armed: false, HuntLimit).Parse();
					var oneFind = new Machine(asWritten[at], text, armed: false, HuntLimit).Find();
					var twoFind = new Machine(lifted[at], text, armed: false, HuntLimit).Find();
					var good1 = true;
					var good2 = true;

					foreach (var byEngine in new[] { false, true })
					{
						var parse1 = byEngine ? inPlace[at].ParseEngine : inPlace[at].ParseMethods;
						var find1  = byEngine ? inPlace[at].FindEngine : inPlace[at].FindMethods;
						var parse2 = byEngine ? made[at].ParseEngine : made[at].ParseMethods;
						var find2  = byEngine ? made[at].FindEngine : made[at].FindMethods;

						if (parse1 == null || parse2 == null)
						{
							good1 = good2 = false;

							continue;
						}

						var answer1 = new RealAnswer(parse1(text), false, text.Length);
						var search1 = new RealAnswer(find1!(text), true, text.Length);
						var answer2 = new RealAnswer(parse2(text), false, text.Length);
						var search2 = new RealAnswer(find2!(text), true, text.Length);

						good1 &= answer1.Accepted == one.Accepted && search1.Accepted == oneFind.Accepted && (!search1.Accepted || search1.Start == oneFind.Start && search1.End == oneFind.End);
						good2 &= answer2.Accepted == two.Accepted && (!two.Accepted || answer2.Derivation == two.Derivation) && search2.Accepted == twoFind.Accepted && (!search2.Accepted || search2.Derivation == twoFind.Derivation);
					}

					if (good1)
						written++;

					if (good2)
						rules++;

					if (one.Accepted != two.Accepted || oneFind.End != twoFind.End || one.Accepted && Levels(one.Derivation) != Levels(two.Derivation) || oneFind.Accepted && Levels(oneFind.Derivation) != Levels(twoFind.Derivation))
						apart++;
				}

			context1?.Unload();
			context2?.Unload();

			var exact = new long[2];
			var read  = new long[2];
			var profile = Profile.Named("real+standing+hosts+counted");

			for (var index = 0; index < grammars; index++)
			{
				var random = C0Gen.Of(seed + 1, index);
				var g      = C0Gen.Grammar(random, profile);

				if (!g.Counted.Any(static counted => counted))
					continue;

				var both = new[] { g, C0Lift.Lift(g) };

				for (var turn = 0; turn < 25; turn++)
				{
					var text = C0Gen.Input(random, profile);

					for (var which = 0; which < 2; which++)
						foreach (var find in new[] { false, true })
						{
							if (Answers(both[which], text, "", find) is not var (plain, design))
								continue;

							read[which]++;

							if (plain == design)
								exact[which]++;
						}
				}
			}

			var good = written == inputs && rules == inputs && apart > 0 && exact[0] == read[0] && exact[1] == read[1];

			if (!good)
				failed++;

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"rule 4, the count is kept per rule: the model of the grammar as written answers as both parsers of the grammar written in place on {written}/{inputs} pinned inputs (verdict, end); the model given the made rules answers as both parsers of the grammar written with them on {rules}/{inputs} (derivation); the two models part on {apart}/{inputs}; the memo against the plain machine: {read[0] - exact[0]} different in {read[0]} readings as written, {read[1] - exact[1]} different in {read[1]} with the made rules{(good ? "" : " **FAILS**")}"));
		}

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"c0 frozen seed {seed}: {failed} FAIL"));

		return failed == 0 ? 0 : 1;
	}
}
