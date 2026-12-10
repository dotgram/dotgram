using System.Globalization;
using System.Text;

namespace MemoModel;

/// <summary>
/// One family: a grammar aimed at one ingredient of a key, the inputs that tell, and the control that leaves the
/// ingredient out. The design has to answer as the plain machine does on every one; the control has not.
/// </summary>
/// <remarks>
/// <paramref name="Mode"/>: "inline" where the grammar is written for the generator with its choices in place
/// (no derivation to compare: a rule with strengths, a counted rule with the rules it was written with);
/// "outcome" where the generator's parsers are also held to the place and the outcome of every refusal.
/// </remarks>
sealed record Family(string Name, string Class, string Ingredient, string Control, string Rules, string[] Inputs, string Mode = "");

static partial class C0Gate
{
	/// <summary>Every node of a body counted, and the one at a number replaced.</summary>
	static Node Replaced(Node node, ref int at, Func<Node, Node> with)
	{
		if (at-- == 0)
			return with(node);

		switch (node)
		{
			case Seq seq:
			{
				var items = new Node[seq.Items.Length];

				for (var i = 0; i < items.Length; i++)
					items[i] = Replaced(seq.Items[i], ref at, with);

				return new Seq(items);
			}

			case Alt alt:
			{
				var items = new Node[alt.Alts.Length];

				for (var i = 0; i < items.Length; i++)
					items[i] = Replaced(alt.Alts[i], ref at, with);

				return new Alt(items);
			}

			case Rep rep:      return new Rep(Replaced(rep.Body, ref at, with), rep.Min, rep.Max);
			case Look look:    return new Look(Replaced(look.Body, ref at, with), look.Positive);
			case Atomic group: return new Atomic(Replaced(group.Body, ref at, with));
			default:           return C0Lift.Copy(node);
		}
	}

	static int Size(Node node)
	{
		switch (node)
		{
			case Seq seq:      return 1 + seq.Items.Sum(Size);
			case Alt alt:      return 1 + alt.Alts.Sum(Size);
			case Rep rep:      return 1 + Size(rep.Body);
			case Look look:    return 1 + Size(look.Body);
			case Atomic group: return 1 + Size(group.Body);
			default:           return 1;
		}
	}

	/// <summary>A grammar near another: one part of one rule written otherwise, the rest as it was.</summary>
	internal static Grammar Near(Grammar g, Random random, string alphabet)
	{
		var bodies = g.Bodies.Select(C0Lift.Copy).ToList();
		var rule   = random.Next(bodies.Count);
		var at     = random.Next(Size(bodies[rule]));
		var rules  = bodies.Count;
		var small  = new Profile { Depth = 1 };

		Node Leaf()
		{
			switch (random.Next(6))
			{
				case 0:  return new CallN(random.Next(rules));
				case 1:  return new Host(random.Next(2));
				case 2:  return new Lit(alphabet[random.Next(alphabet.Length)].ToString() + alphabet[random.Next(alphabet.Length)]);
				default: return new Lit(alphabet[random.Next(alphabet.Length)].ToString());
			}
		}

		bodies[rule] = Replaced(bodies[rule], ref at, node =>
		{
			switch (random.Next(11))
			{
				case 0:  return Leaf();
				case 1:  return new Seq([C0Lift.Copy(node), Leaf()]);
				case 2:  return new Seq([Leaf(), C0Lift.Copy(node)]);
				case 3:  return new Alt([C0Lift.Copy(node), Leaf()]);
				case 4:  return new Alt([Leaf(), C0Lift.Copy(node)]);
				case 5:  return new Rep(C0Lift.Copy(node), random.Next(3), random.Next(3) == 0 ? 2 + random.Next(2) : int.MaxValue);
				case 6:  return new Rep(C0Lift.Copy(node), 0, 1);
				case 7:  return new Look(C0Lift.Copy(node), random.Next(2) == 0);
				case 8:  return new Atomic(C0Lift.Copy(node));
				case 9:  return node is Rep rep ? new Rep(C0Lift.Copy(rep.Body), random.Next(3), random.Next(2) == 0 ? Math.Max(1, random.Next(4)) : int.MaxValue) : new Seq([C0Lift.Copy(node), C0Lift.Copy(node)]);
				default: return node is Alt alt && alt.Alts.Length > 1 ? new Alt([.. alt.Alts.Reverse().Select(C0Lift.Copy)]) : C0Gen.Node(random, small, 1, rules, false);
			}
		});

		// A repetition written with fewer at most than at least is none.
		return Built(g.Names, bodies.Select(Sound).ToList());
	}

	static Node Sound(Node node)
	{
		switch (node)
		{
			case Seq seq:      return new Seq([.. seq.Items.Select(Sound)]);
			case Alt alt:      return new Alt([.. alt.Alts.Select(Sound)]);
			case Rep rep:      return new Rep(Sound(rep.Body), rep.Min, Math.Max(rep.Max, Math.Max(1, rep.Min)));
			case Look look:    return new Look(Sound(look.Body), look.Positive);
			case Atomic group: return new Atomic(Sound(group.Body));
			default:           return node;
		}
	}

	/// <summary>The characters a grammar's literals and sets are written with, and a space.</summary>
	internal static string Alphabet(Grammar g)
	{
		var chars = new SortedSet<char> { ' ' };

		void Walk(Node node)
		{
			switch (node)
			{
				case Lit lit:      chars.UnionWith(lit.Text); break;
				case Cls cls:      chars.UnionWith(cls.Chars.Length > 4 ? cls.Chars[..2] : cls.Chars); break;
				case Seq seq:      foreach (var item in seq.Items) Walk(item); break;
				case Alt alt:      foreach (var item in alt.Alts) Walk(item); break;
				case Rep rep:      Walk(rep.Body); break;
				case Look look:    Walk(look.Body); break;
				case Atomic group: Walk(group.Body); break;
			}
		}

		foreach (var body in g.Bodies)
			Walk(body);

		return new string([.. chars]);
	}

	/// <summary>An input near one that tells: a part of it repeated, a character taken away or put in; or any text of the alphabet.</summary>
	static string NearInput(string[] witnesses, string alphabet, Random random)
	{
		if (witnesses.Length == 0 || random.Next(3) == 0)
		{
			var chars = new char[random.Next(13)];

			for (var at = 0; at < chars.Length; at++)
				chars[at] = alphabet[random.Next(alphabet.Length)];

			return new string(chars);
		}

		var text = new StringBuilder(witnesses[random.Next(witnesses.Length)]);

		for (var edits = random.Next(4); edits > 0 && text.Length < 24; edits--)
		{
			var at = random.Next(text.Length + 1);

			switch (random.Next(4))
			{
				case 0:
					if (text.Length > 0)
						text.Remove(Math.Min(at, text.Length - 1), 1);

					break;

				case 1:
					text.Insert(at, alphabet[random.Next(alphabet.Length)]);

					break;

				default:
					if (text.Length > 0)
					{
						var from  = Math.Min(at, text.Length - 1);
						var width = 1 + random.Next(Math.Min(3, text.Length - from));

						text.Insert(from, string.Concat(Enumerable.Repeat(text.ToString(from, width), 1 + random.Next(3))));
					}

					break;
			}
		}

		return text.ToString();
	}

	// c0 families [seed] [grammars near each] [inputs a grammar] [name]
	//     every family: the design on its inputs, the control on them, the generator's parsers on them, and the
	//     generator aimed at it (grammars near the family's, inputs near the ones that tell)
	static int FamiliesRun(string[] args)
	{
		var seed    = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
		var near    = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 300;
		var inputs  = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 30;
		var only    = args.Length > 5 ? args[5] : "";
		var failed  = 0;
		var chosen  = Families.Where(family => only.Length == 0 || family.Name == only).ToArray();
		var parsed  = chosen.Select(static family => C0Text.Parse(family.Rules)).ToArray();
		var reals   = new Real[chosen.Length];
		var written = Enumerable.Range(0, chosen.Length).Where(f => !chosen[f].Mode.Contains("inline", StringComparison.Ordinal)).ToArray();
		var inPlace = Enumerable.Range(0, chosen.Length).Where(f => chosen[f].Mode.Contains("inline", StringComparison.Ordinal)).ToArray();
		var first1  = C0Farm.Build([.. written.Select(f => parsed[f])], find: true, out var context);
		var second  = C0Farm.Build([.. inPlace.Select(f => parsed[f])], find: true, out var context2, inline: true);

		for (var at = 0; at < written.Length; at++)
			reals[written[at]] = first1[at];

		for (var at = 0; at < inPlace.Length; at++)
			reals[inPlace[at]] = second[at];

		Console.WriteLine("| family | class | ingredient | control | the design on its inputs | the control on them | the model's memo on them | generator's parsers | fourth subject | aimed: grammars, readings | design differs | control differs | control over the limit |");
		Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---:|---:|---:|");

		for (var f = 0; f < chosen.Length; f++)
		{
			var family = chosen[f];
			var g      = parsed[f];
			var real   = reals[f];

			// The inputs that tell.
			var same  = 0;
			var tells = 0;

			foreach (var input in family.Inputs)
			{
				var text = input == "-" ? "" : input;
				var ok   = true;
				var told = false;

				foreach (var find in new[] { false, true })
				{
					// (A search of a grammar with a guard is not compared: the memo's sentence for a guard is held to whole parses.)
					if (find && g.Bodies.Any(Guards))
						continue;

					if (Answers(g, text, "", find) is not var (plain, withMemo) || plain != withMemo)
						ok = false;
					else if (family.Control.Length > 0 && Answers(g, text, family.Control, find) is var (_, broken) && broken != plain && broken != "over the limit")
						told = true;
				}

				if (ok)
					same++;

				if (told)
					tells++;
			}

			// The generator's parsers on the same inputs, where it takes the grammar as written.
			var parsers = real.Rewritten ? "read as left recursion" : real.RefusedMethods is { } why ? "refused: " + why.Split(':')[0] : "";
			var inline  = family.Mode.Contains("inline", StringComparison.Ordinal);
			var outcome = family.Mode.Contains("outcome", StringComparison.Ordinal);
			var apart   = false;
			var fourth  = "—";

			// What the model's memo does on the family's inputs: a family on which it serves nothing and cuts nothing holds nothing.
			var did = (Served: Machine.ServedFirst + Machine.ServedNext + Machine.ServedNone, Switched: Machine.SwitchedAtReturn + Machine.SwitchedAtEnd, Cut: Machine.CutByCell + Machine.CutByPlace + Machine.CutByWanted, Cells: Machine.CellsMade);

			foreach (var input in family.Inputs)
				foreach (var find in new[] { false, true })
					Answers(g, input == "-" ? "" : input, "", find);

			did = (Machine.ServedFirst + Machine.ServedNext + Machine.ServedNone - did.Served, Machine.SwitchedAtReturn + Machine.SwitchedAtEnd - did.Switched, Machine.CutByCell + Machine.CutByPlace + Machine.CutByWanted - did.Cut, Machine.CellsMade - did.Cells);

			// Where it serves nothing and cuts nothing, the family holds what the memo must keep apart: the design is
			// right by not acting, and only a memo built without the ingredient acts (the control; on the engine, its own).
			var modelDid = string.Create(CultureInfo.InvariantCulture, $"{did.Cells} cells, served {did.Served}, switched {did.Switched}, cut {did.Cut}{(did.Served + did.Switched + did.Cut == 0 ? " (kept apart only)" : "")}");

			// The fourth subject, the engine with the memo: whatever the engine answers, to the letter but for the
			// messages the memo changes on purpose; and what its memo did on these inputs.
			if (real.ParseFourth != null && real.ParseEngine != null)
			{
				var equal  = 0;
				var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
				var done   = 0L;

				foreach (var input in family.Inputs)
				{
					var text   = input == "-" ? "" : input;
					var engine = real.ParseEngine(text);
					var with   = real.ParseFourth(text);

					if ((with == engine || C0Farm.OnPurpose(engine, with) != null) && real.FindFourth!(text) == real.FindEngine!(text))
						equal++;

					done += C0Farm.Did(real.MemoFourth!(), counts);
				}

				var breaks = family.Control.Length > 0 && C0Farm.FourthBreak == family.Control;

				fourth = string.Create(CultureInfo.InvariantCulture, $"{(breaks ? "built without its ingredient: " : "")}same {equal}/{family.Inputs.Length}; its memo: {(done == 0 ? "NOT REACHED" : string.Join(", ", counts.Select(static pair => pair.Key + " " + pair.Value.ToString(CultureInfo.InvariantCulture))))}");

				// Built without the family's ingredient, the engine's memo has to be told by the family's inputs: the spike's exit.
				apart = breaks ? equal == family.Inputs.Length : equal != family.Inputs.Length || C0Farm.Strict && done == 0;
			}
			else if (C0Farm.Fourth.Length > 0)
			{
				fourth = "none: " + (real.RefusedFourth ?? real.RefusedEngine ?? "").Split(':')[0];
			}

			if (parsers.Length == 0)
			{
				var agree = 0;

				foreach (var input in family.Inputs)
				{
					var text  = input == "-" ? "" : input;
					var plain = new Machine(g, text, armed: false, HuntLimit).Parse();
					var found = new Machine(g, text, armed: false, HuntLimit).Find();
					var good  = true;

					foreach (var (parse, find) in new[] { (real.ParseMethods, real.FindMethods), (real.ParseEngine, real.FindEngine) })
					{
						if (parse == null)
							continue;

						var answer = new RealAnswer(parse(text), false, text.Length);
						var search = new RealAnswer(find!(text), true, text.Length);

						good &= answer.Accepted == plain.Accepted && (!answer.Accepted || inline || answer.Derivation == plain.Derivation);
						good &= search.Accepted == found.Accepted && (!search.Accepted || search.Start == found.Start && search.End == found.End && (inline || search.Derivation == found.Derivation));

						// The place and the outcome of a refusal: the mark of input that ran out, as the model has it.
						if (outcome && !answer.Accepted && !plain.Accepted)
							good &= answer.Position == Math.Max(0, plain.Furthest) && answer.Outcome == "Starved" == plain.Starved;
					}

					if (good)
						agree++;
				}

				parsers = string.Create(CultureInfo.InvariantCulture, $"same {agree}/{family.Inputs.Length}{(inline ? " (verdict, end)" : "")}{(outcome ? " (with place and outcome)" : "")}");
				apart  |= agree != family.Inputs.Length;
			}

			// The generator aimed at the family.
			var random   = C0Gen.Of(seed, f);
			var alphabet = Alphabet(g);
			var grammars = 0;
			var readings = 0L;
			var design   = 0L;
			var control  = 0L;
			var over     = 0L;
			var slower   = 0L;
			string? first = null;

			for (var one = 0; one < near; one++)
			{
				Grammar mutant;

				try
				{
					mutant = one == 0 ? g : Near(Near(g, random, alphabet), random, alphabet);
				}
				catch (InvalidOperationException)
				{
					continue;
				}

				// A guard over a rule that comes back to itself where it stands is not in the model (the design reads it
				// in a mode of its own, which nothing here has): such a grammar is not drawn by the generator either.
				if (mutant.Bodies.Any(Guards) && mutant.Counted.Any(static counted => counted))
					continue;

				grammars++;

				var seen = new HashSet<string>(StringComparer.Ordinal);

				for (var turn = 0; turn < inputs; turn++)
				{
					var text = NearInput(family.Inputs.Select(static input => input == "-" ? "" : input).ToArray(), alphabet, random);

					if (!seen.Add(text))
						continue;

					foreach (var find in new[] { false, true })
					{
						if (Answers(mutant, text, "", find) is not var (plain, armed))
							continue;

						// The memo past the step limit where the plain machine was not: read again with ten times the
						// steps, and counted apart (the memo did not answer otherwise, it worked more).
						if (armed == "over the limit")
						{
							slower++;

							if (Answers(mutant, text, "", find, 10) is var (_, again))
								armed = again;
						}

						readings++;

						if (plain != armed)
						{
							design++;
							first ??= $"DESIGN DIFFERS on {C0Text.Show(mutant)} input '{text}'{(find ? " (search)" : "")}: plain {plain} | with the memo {armed}";
						}

						if (family.Control.Length == 0 || Answers(mutant, text, family.Control, find) is not var (_, broken))
							continue;

						if (broken == "over the limit")
							over++;
						else if (broken != plain)
							control++;
					}
				}
			}

			var good0 = same == family.Inputs.Length && design == 0 && (family.Control.Length == 0 || tells > 0) && !apart;

			if (!good0)
				failed++;

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {family.Name} | {family.Class} | {family.Ingredient} | {(family.Control.Length == 0 ? "—" : family.Control)} | same {same}/{family.Inputs.Length} | {(family.Control.Length == 0 ? "—" : $"differs {tells}/{family.Inputs.Length}")} | {modelDid} | {parsers} | {fourth} | {grammars}, {readings} | {design}{(slower > 0 ? $" ({slower} read in more steps with the memo than the limit, the plain machine under it)" : "")} | {(family.Control.Length == 0 ? "—" : control.ToString(CultureInfo.InvariantCulture))} | {(family.Control.Length == 0 ? "—" : over.ToString(CultureInfo.InvariantCulture))} |{(good0 ? "" : " **FAILS**")}"));

			if (first != null)
				Console.WriteLine("    " + first);
		}

		context?.Unload();
		context2?.Unload();

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"c0 families seed {seed}: {chosen.Length} families, {near} grammars near each x {inputs} inputs; {failed} FAIL (the design differs somewhere, a control differs nowhere on its own inputs, or a parser of the generator answers otherwise than the model on them)"));

		return failed == 0 ? 0 : 1;
	}
}
