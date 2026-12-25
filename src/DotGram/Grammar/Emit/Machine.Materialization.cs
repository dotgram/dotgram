using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Turning an accepted derivation into values, once there is one.
/// </summary>
/// <remarks>
/// Recognition records and construction runs afterwards, over what was accepted rather
/// than over everything that was tried (docs/internal/implementation.md §3). So this is a pass of
/// its own: it starts when the parse has succeeded, walks the arena the parse left, and
/// knows about grammars only through the types their rules can produce — one table for
/// each, so that a value which is a struct is not boxed on its way in.
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// The walk, as a method of its own rather than written out wherever a parse accepts.
	/// </summary>
	/// <remarks>
	/// Emitted for every grammar that builds anything, not only for one whose guards read a
	/// value mid-parse. The automaton is one method and the walk is large; leaving it inline
	/// grew the one method whose size docs/internal/next.md's "Future optimization gate" measured as
	/// the thing still worth moving. Naming it also lets a profiler say what materialization
	/// costs, which nothing could while it was part of a method that is also the whole
	/// recognizer.
	/// </remarks>
	void EnsureMaterializer()
	{
		if (_materializer)
			return;

		_materializer = true;

		var helper = new Writer(0);

		using (helper.Block(
			$"static void {Tag.Named("Materialize")}({InputType} text, Parser_DotGram parser, " +
			$"ParserArena_DotGram entries{InputParameter}{TokensParameter}{ContextParameter}{ReadingParameter}" +
			(Caches ? ", int materializeFrom = 0)" : ")")))
			Materialize(helper, cached: Caches);

		_extra.Add(helper.ToString());
	}

	/// <summary>
	/// Turns an accepted derivation into values, walking whatever the arena holds since the
	/// last call.
	/// </summary>
	void Materialize(Writer file, bool cached)
	{
		var declared = file.Length;

		file.Line("var values = parser.Materialization(entries.Count);");
		DeclareTables(file);

		if (cached)
			file.Line("var built  = parser.Materialized();");

		file.Line("var linkHeads = parser.MaterializationHeads();");
		file.Line("var linkNexts = parser.MaterializationNexts();");
		file.Line();

		// Grown, not rebuilt from zero: a link written on an earlier, smaller call is still
		// the answer for that index, so only what has not been linked yet needs the walk.
		using (file.Block(
			"for (var derivationAt = parser.LinkedUpTo; derivationAt < entries.Count; derivationAt++)"))
		{
			file.Line("var derivation = entries[derivationAt];");

			// Asked of the entry, as Truncate asks it when it takes a link away again: the
			// kinds linked and the kinds unlinked are one list.
			using (file.Block("if (derivation.Linked && derivation.CallIndex >= 0)"))
			{
				file.Line("linkNexts[derivationAt] = linkHeads[derivation.CallIndex];");
				file.Line("linkHeads[derivation.CallIndex] = derivationAt;");
			}
		}
		file.Line("parser.LinkedUpTo = entries.Count;");

		MarkChain(file);

		// A transparent rule may have completed before a surrounding path backtracked and
		// selected another derivation. Such completed entries can remain useful as history,
		// but only calls reached through RuleCapture from the accepted root may run user
		// construction code.
		//
		// Two shapes, and which one applies is the same question `cached` already answers:
		// what the marks mean when this is entered.
		//
		// Without caching this runs once, at `Accept:`, and the root call is the only thing
		// marked — so the accepted value tree can be reached from it, and the calls it
		// reaches kept rather than looked for a second time. A URL scans twenty-odd entries
		// twice to act on two.
		//
		// With caching a `when` guard calls this mid-parse, having marked whichever values
		// its own condition asks for: the marked set is then not reachable from the root
		// and not knowable without looking. The guard supplies the earliest unbuilt
		// capture it marked: descendants have later arena indices, so preceding fields
		// need not be scanned again on every guard. Acceptance uses the default bound
		// of zero. Seeding a walk from the root would build a different set from the one the
		// guard asked about, which is the sort of thing the guard tests in
		// `GeneratorDriverTests` exist to catch, and did.
		file.Line();

		if (cached)
		{
			using (file.Block("for (var ownerAt = materializeFrom; ownerAt < entries.Count; ownerAt++)"))
			{
				file.Line("if (!global::System.Object.ReferenceEquals(values[ownerAt], parser)) continue;");

				using (file.Block(
					"for (var capturedAt = linkHeads[ownerAt]; capturedAt >= 0; " +
					"capturedAt = linkNexts[capturedAt])"))
				{
					file.Line("var candidate = entries[capturedAt];");
					file.Line("if (candidate.Kind == ParserEntry.RuleCapture && !built[candidate.Position])");
					file.Then("values[candidate.Position] = parser;");

					// What building a value threw where it was read is thrown where the value is reached
					// (BuildsInOrder): by a guard, or by a construction built where it is read in turn.
					if (HoldsOrdered)
						file.Line(
							"else if (candidate.Kind == ParserEntry.RuleCapture && " +
							"values[candidate.Position] is Parser_DotGram.Fault held) held.Thrown.Throw();");
				}
			}
		}
		else
		{
			file.Line("values[0] = parser;");
			file.Line();
			file.Line("var owners     = parser.MaterializationOwners();");
			file.Line("var ownerCount = 0;");
			file.Line();
			file.Line("owners[ownerCount++] = 0;");
			file.Line();

			// Grows while it is walked, which is the whole of the breadth-first order: a
			// call appended here is one whose own captures have not been looked at yet.
			// The mark doubles as the guard against keeping the same call twice — a scan
			// visits an index once however many ways it was reached, and a list would
			// otherwise run that call's `=>` once per way.
			using (file.Block("for (var ownerIndex = 0; ownerIndex < ownerCount; ownerIndex++)"))
			{
				file.Line("var ownerAt = owners[ownerIndex];");
				file.Line();

				using (file.Block(
					"for (var capturedAt = linkHeads[ownerAt]; capturedAt >= 0; " +
					"capturedAt = linkNexts[capturedAt])"))
				{
					file.Line("var candidate = entries[capturedAt];");
					file.Line();

					using (file.Block(
						"if (candidate.Kind == ParserEntry.RuleCapture && " +
						"!global::System.Object.ReferenceEquals(values[candidate.Position], parser))"))
					{
						file.Line("values[candidate.Position] = parser;");
						file.Line("owners[ownerCount++] = candidate.Position;");
					}
				}
			}
		}

		if (_recoveryPlans.Count > 0)
		{
			file.Line();

			// A requested recovery is itself a root; an indirectly requested one follows
			// its owning call. Neither can precede the earliest root of this walk.
			using (file.Block(cached
				? "for (var recoveryAt = materializeFrom; recoveryAt < entries.Count; recoveryAt++)"
				: "for (var recoveryAt = 0; recoveryAt < entries.Count; recoveryAt++)"))
			{
				file.Line("var recovered = entries[recoveryAt];");
				file.Line(
					"if (recovered.Kind != ParserEntry.Recovery || recovered.CallIndex < 0 || " +
					(cached ? "built[recoveryAt] || " : "") +
					"!global::System.Object.ReferenceEquals(values[recoveryAt], parser) && " +
					"!global::System.Object.ReferenceEquals(values[recovered.CallIndex], parser)) continue;");

				using (file.Block("switch (recovered.State)"))
					foreach (var recovery in _recoveryPlans)
						MaterializeRecovery(file, recovery);

				if (cached)
					file.Line("built[recoveryAt] = true;");
			}
		}

		// A value has to be built before the call that reads it is, and both shapes say so
		// the same way round, by different means.
		//
		// The list was built outwards from the root, so back to front is every child before
		// its parent whatever the arena looks like. Descending index says the same only
		// because a child's call is written after its parent's — true, and true by an
		// invariant a walk over a list does not have to depend on.
		//
		// The kind and the mark are tested in both: one compare each against something
		// already in hand, and neither is a fact this walk is the right place to be
		// certain about.
		file.Line();

		var parts = MaterializeParts();

		using (file.Block(cached
			? "for (var completedAt = entries.Count - 1; completedAt >= materializeFrom; completedAt--)"
			: "for (var ownerIndex = ownerCount - 1; ownerIndex >= 0; ownerIndex--)"))
		{
			if (!cached)
				file.Line("var completedAt = owners[ownerIndex];");

			file.Line("var completed = entries[completedAt];");
			file.Line(
				"if (completed.Kind != ParserEntry.Completed || " +
				(cached ? "built[completedAt] || " : "") +
				"!global::System.Object.ReferenceEquals(values[completedAt], parser)) continue;");

			using (file.Block("switch (completed.RuleIndex)"))
			{
				if (parts.Count == 1)
				{
					foreach (var rule in parts[0])
						MaterializeRule(file, rule);
				}
				else
				{
					for (var part = 0; part < parts.Count; part++)
					{
						foreach (var rule in parts[part])
							file.Line($"case {_ruleIds[rule]}:");

						using (file.Indent())
						{
							file.Line($"{Tag.Named("MaterializePart", part)}(text, completedAt);");
							file.Line("break;");
						}
					}
				}
			}

			if (cached)
				file.Line("built[completedAt] = true;");
		}

		// Local functions, for the same reason the recognizer is written in them
		// (Machine.Parts.cs): the compiler below stops optimizing a method past about two
		// thousand basic blocks, the limit is per method, and `ExpressionParser`'s
		// materializer was past it on its own. The C# compiler writes the frame that
		// carries the tables and the arena into each part; the span cannot be a field of
		// any frame and is handed over instead.
		if (parts.Count > 1)
			for (var part = 0; part < parts.Count; part++)
			{
				file.Line();

				using (file.Block(
					$"void {Tag.Named("MaterializePart", part)}(" +
					$"{InputType} text, int completedAt)"))
				{
					file.Line("var completed = entries[completedAt];");
					file.Line();

					using (file.Block("switch (completed.RuleIndex)"))
						foreach (var rule in parts[part])
							MaterializeRule(file, rule);
				}
			}

		foreach (var rule in _rules)
		{
			if (!SplitConstruction(rule)) continue;
			for (var part = 0; part * FactoriesPerPart < _factories[rule].Count; part++)
			{
				file.Line();

				using (file.Block($"void {ConstructionPart(rule, part)}({InputType} text, int completedAt, int chosen)"))
				{
					file.Line("var completed = entries[completedAt];");
					using (file.Block("switch (completed.RuleIndex)"))
						MaterializeRule(file, rule, part * FactoriesPerPart);
				}
			}
		}

		// A recognizer of the host asked again for its value is handed the segment it was handed
		// while the input was read (CSharpEmitter.SegmentOf), and where that ends is kept the same way.
		if (_graph.Segmented && file.Contains("ref segmentEnd", declared))
		{
			declared = file.InsertLine(declared, "var segmentFrom = 0;");
			file.InsertLine(declared, "var segmentEnd  = -1;");
		}
	}

	/// <summary>
	/// The value rules, in as few groups as will each keep its cases inside the budget.
	/// </summary>
	/// <remarks>
	/// Estimated the way the recognizer's states are — each rule's cases rendered once to
	/// count what branches — and divided evenly for the same reason `PlanParts` divides
	/// evenly: filling to the budget leaves the last group nearly empty and the rest on the
	/// line. One group is the common case and is written exactly as it always was.
	/// </remarks>
	List<List<RuleSymbol>> MaterializeParts()
	{
		var rules = new List<RuleSymbol>();
		var costs = new List<int>();
		var whole = 0;

		foreach (var rule in _rules)
		{
			if (ValueRule(rule) < 0)
				continue;

			var rendered = new Writer(0);

			MaterializeRule(rendered, rule);

			var cost = Branches(rendered.ToString());

			rules.Add(rule);
			costs.Add(cost);

			whole += cost;

			var largest = cost;

			if (SplitConstruction(rule))
				for (var first = 0; first < _factories[rule].Count; first += FactoriesPerPart)
				{
					var construction = new Writer(0);
					MaterializeRule(construction, rule, first);
					largest = Math.Max(largest, Branches(construction.ToString()));
				}

			if (largest > Limit)
				Oversize(
					$"Building the value of '{rule.Name}' is estimated at {largest} basic " +
					$"blocks in one switch case; past about {Limit}, the JIT compiles the " +
					"method holding it without optimization. " +
					"Splitting the rule, or building the value in a method of your own " +
					"called from its '=>', restores optimization.", rule);
		}

		if (whole <= Budget || rules.Count < 2)
			return [rules];

		var parts   = new List<List<RuleSymbol>>();
		var count   = (whole + Budget * 9 / 10 - 1) / (Budget * 9 / 10);
		var each    = whole / count + 1;
		var current = new List<RuleSymbol>();
		var carried = 0;

		for (var at = 0; at < rules.Count; at++)
		{
			if (current.Count > 0 && carried + costs[at] > each)
			{
				parts.Add(current);

				current = [];
				carried = 0;
			}

			current.Add(rules[at]);

			carried += costs[at];
		}

		if (current.Count > 0)
			parts.Add(current);

		return parts;
	}

	bool IsExtent(RuleSymbol rule)
	{
		return _results.QualifiedOf(rule) == "SourceSpan";
	}

	/// <summary>
	/// Reading a rule's value out of the parse — which for an extent means not reading it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The value table is <c>object?</c> because one automaton serves every rule: what
	/// completed at a position could be any of their types, and the same slot doubles as the
	/// mark saying a value is reachable and unbuilt. That is what puts a struct in a box.
	/// </para>
	/// <para>
	/// An extent needs no slot at all. The entry left where the rule completed already holds
	/// the position it began at and the position it reached — the span is those two numbers,
	/// one array along, and copying them into the table would box them to say what is already
	/// said.
	/// </para>
	/// </remarks>
	/// <summary>
	/// A slot's value, as a member that gathers from several slots holds it: read from the
	/// table of the type its own rule builds, where those types differ
	/// (<see cref="ResultMember.Element"/>).
	/// </summary>
	string Gathered(int offset, ResultMember member, string element, string index)
	{
		if (member.Element is null)
			return ValueFrom(element, index);

		var read = $"default({element})!";

		foreach (var slot in member.Slots.Reverse())
			read = $"candidate.State == {offset + slot} ? ({element}){ValueFrom(_results.ValueOf(_slotRules[offset + slot]), index)} : {read}";

		return read;
	}

	string ValueFrom(string type, string index)
	{
		return type == "SourceSpan"
			? Span($"entries[{index}].Position", $"entries[{index}].Value - entries[{index}].Position")
			: TableFor(type) >= 0
				? $"values{Table(type)}[{index}]"
				: $"({type})values[{index}]!";
	}

	/// <summary>Writing a rule's value where whatever reads it will look.</summary>
	/// <remarks>
	/// The object table keeps the mark rather than the value, so it is cleared here: what
	/// stops a value being built twice is that the mark is gone, and the mark is the only
	/// thing that was ever in there.
	/// </remarks>
	/// <remarks>
	/// A value used to take the mark's place by being written over it. It no longer does —
	/// the mark says a value is reachable and unbuilt, and it now outlives the building. What
	/// stops a second build is <c>built</c>, which is what the guard path always used; the
	/// walk that only runs once never needed either.
	/// </remarks>
	string ValueInto(string type, string index)
	{
		return TableFor(type) >= 0 ? $"values{Table(type)}[{index}]" : $"values[{index}]";
	}

	/// <summary>
	/// Handing the root's value out, which is the one place a type has to be forgotten.
	/// </summary>
	/// <remarks>
	/// It leaves through <c>out object?</c>, because the recognizer serves every publication
	/// and they do not agree on a type. So a struct is boxed here — once, at the boundary,
	/// where a caller is about to be handed the answer anyway, rather than once per value
	/// built on the way to it. Which table to take it from is the one thing not known until
	/// the call: <c>rootRule</c> says which rule was asked for.
	/// </remarks>
	void RootValue(Writer file)
	{
		using (file.Block("switch (rootRule)"))
		{
			if (_rules.Count > 512)
			{
				// The number of semantic rules need not multiply identical table reads.
				foreach (var group in _rules.Where(rule => ValueRule(rule) >= 0).GroupBy(rule =>
					IsExtent(rule) ? "null" : ValueFrom(_results.QualifiedOf(rule)!, "0")))
				{
					foreach (var rule in group) file.Line($"case {_ruleIds[rule]}:");
					using (file.Indent())
					{
						file.Line($"recognized = {group.Key};");
						file.Line("break;");
					}
				}
			}
			else
				foreach (var rule in _rules)
				{
					if (ValueRule(rule) < 0)
						continue;

					file.Line($"case {_ruleIds[rule]}:");

					using (file.Indent())
					{
						// An extent was never put anywhere: the wrapper works it out from the
						// position it gave and the one it was told.
						file.Line(IsExtent(rule)
							? "recognized = null;"
							: $"recognized = {ValueFrom(_results.QualifiedOf(rule)!, "0")};");
						file.Line("break;");
					}
				}

			file.Line("default:");

			using (file.Indent())
			{
				file.Line("recognized = values[0];");
				file.Line("break;");
			}
		}
	}

	/// <summary>The tables in view wherever values are read or written.</summary>
	void DeclareTables(Writer writer)
	{
		foreach (var type in MaterializationTypes)
			writer.Line($"var values{Table(type)} = parser.Materialization{Table(type)}();");
	}

	// A guard over scalar leaves has no dependency tree to walk. Build just the
	// requested values, at the same demand point and in descending arena order as
	// Materialize. Keep the ordinary cache so rollback invalidation and final
	// construction agree with guards that still use the general materializer.
	void MaterializeScalarGuard(Writer file, IReadOnlyList<(ResultMember Member, IReadOnlyList<int> Slots)> visible)
	{
		var requested = new List<int>();

		for (var i = 0; i < visible.Count; i++)
			if (visible[i].Member.Rule is not null)
				requested.Add(i);

		if (requested.Count == 1)
		{
			var index = requested[0];

			using (file.Block($"if (guardCaptured{index}At >= 0 && !guardBuilt[guardCaptured{index}At])"))
				Build(index, $"guardCaptured{index}At");

			return;
		}

		foreach (var index in requested)
			file.Line($"var guardPending{index} = guardCaptured{index}At >= 0 && " +
				$"!guardBuilt[guardCaptured{index}At] ? guardCaptured{index}At : -1;");

		using (file.Block("while (true)"))
		{
			var greatest = $"guardPending{requested[0]}";

			for (var i = 1; i < requested.Count; i++)
				greatest = $"global::System.Math.Max({greatest}, guardPending{requested[i]})";

			file.Line($"var guardAt = {greatest};");
			file.Line("if (guardAt < 0) break;");

			foreach (var index in requested)
				using (file.Block($"if (guardAt == guardPending{index})"))
				{
					// Two captures can name one completed call. Construct it once.
					using (file.Block("if (!guardBuilt[guardAt])"))
						Build(index, "guardAt");

					file.Line($"guardPending{index} = -1;");
				}
		}

		void Build(int index, string at)
		{
			var rule    = visible[index].Member.Rule!;
			var type    = _results.QualifiedOf(rule)!;
			var factory = _factories[rule][0];
			var target  = TableFor(type) >= 0 ? ValueInto(type, at) : $"guardValues[{at}]";

			file.Line($"var completed = entries[{at}];");
			file.Line($"var captured0 = {Cut("completed.Position", "completed.Value - completed.Position")};");
			file.Line($"{target} = " + Offered(factory,
				$"{factory.Method}({string.Join(", ", FactoryArguments(file, factory, _graph.Results[rule], at))})",
				Placed("completed.Position"), "completed.Value - completed.Position") + ";");
			file.Line($"guardBuilt[{at}] = true;");
		}
	}

	void MaterializeRule(Writer file, RuleSymbol rule, int firstFactory = -1)
	{
		// A rule that builds nothing of its own is a type the grammar generates, which holds the text of its captures as strings.
		using (OwnText(_factories[rule].Count == 0))
			MaterializeRuleBody(file, rule, firstFactory);
	}

	void MaterializeRuleBody(Writer file, RuleSymbol rule, int firstFactory)
	{
		var offset    = _captureOffsets[rule];
		var members   = _graph.Results[rule];
		var type      = _results.QualifiedOf(rule)!;
		var factories = _factories[rule];

		// The only capture covers the completed call exactly. Its two positions are
		// already in Completed, including when recognition took the diagnostic path.
		// Keep construction in this demand-driven pass; only the capture walk disappears.
		if (ScalarScanner(rule) is not null)
		{
			using (file.Block($"case {_ruleIds[rule]}:"))
			{
				file.Line($"var captured0 = {Cut("completed.Position", "completed.Value - completed.Position")};");
				file.Line(
					$"{ValueInto(type, "completedAt")} = " + Offered(factories[0],
					$"{factories[0].Method}({string.Join(", ", FactoryArguments(file, factories[0], members, "completedAt"))})",
					Placed("completed.Position"), "completed.Value - completed.Position") + ";");
				file.Line("break;");
			}

			return;
		}

		// Its value is the entry it left, so the walk has nothing to run here. The case is
		// still written: the switch is over every rule that has a value, and this one has.
		if (IsExtent(rule))
		{
			using (file.Block($"case {_ruleIds[rule]}:"))
				file.Line("break;");

			return;
		}

		// A terminal the lexer swallowed: what the arena holds is one token, and what the
		// rule builds was written against parts of it that no longer exist separately. So it
		// is read again — the rule's own character machine over exactly the text the token
		// covers, which is the same code an unsplit parser would have run here.
		if (_settings.Reread is not null && _settings.Reread.Contains(rule))
		{
			using (file.Block($"case {_ruleIds[rule]}:"))
			{
				file.Line(
					$"{ValueInto(type, "completedAt")} = " +
					$"{CSharpEmitter.Named("Value", CSharpEmitter.IdentifierOf(rule))}(" +
					TokenOf("completed.Position") + ");");
				file.Line("break;");
			}

			return;
		}

		// A value-returning external recognizer (§7.1's third row) has no captures to walk
		// and no factory to call — recognition already ran the method once, speculatively,
		// keeping only the bool and the position it moved (Machine.cs's Node.External
		// case). Its value is recovered the same way any other typed value is here: on
		// demand, from what the arena recorded — completed.Position is where the call
		// began (Machine.cs's Return: label), which is all the method needs to be asked
		// again.
		if (_graph.Externals.TryGetValue(rule, out var method))
		{
			using (file.Block($"case {_ruleIds[rule]}:"))
			{
				// Asked again without its mark: recognition held the same call to it already, and a statement has to
				// be the call itself for the value to be assigned after it.
				var external = (Node.External)_graph.Bodies[rule] with { Least = 0 };

				file.Line("var externalPos = completed.Position;");
				file.Line(ExternalCall(external, "externalPos", "var externalValue", type) + ";");
				file.Line($"{ValueInto(type, "completedAt")} = externalValue;");
				file.Line("break;");
			}

			return;
		}

		using (file.Block($"case {_ruleIds[rule]}:"))
		{
			// A fold with no `=>` anywhere has no constructions to apply in turn: its value is the
			// record of what the call captured (§4.1), built as any other rule's is below, which
			// is what the direct reader builds as well. Folding it would walk no constructions
			// and leave the value unset.
			if (_graph.Folds.ContainsKey(rule) && factories.Count > 0)
			{
				MaterializeFold(file, rule, type, offset, factories);
				file.Line("break;");

				return;
			}

			if (firstFactory < 0 && SplitConstruction(rule))
			{
				ChooseConstruction(file);

				using (file.Block($"switch (chosen / {FactoriesPerPart})"))
					for (var part = 0; part * FactoriesPerPart < factories.Count; part++)
					{
						file.Line($"case {part}:");
						using (file.Indent())
						{
							file.Line($"{ConstructionPart(rule, part)}(text, completedAt, chosen);");
							file.Line("break;");
						}
					}

				file.Line("break;");

				return;
			}

			// One walk of a call's captures, not one per member. The list is chained through
			// `linkNexts`, so every step of it is a load from somewhere else in the arena
			// again — walking it once per member had a rule of five members chase the same
			// pointers five times. `MaterializationCost.cs` is what said this was worth
			// finding: of what captures cost, seven eighths is this machinery and one
			// eighth is the strings it ends in.
			//
			// A sequence member keeps two walks of its own. It has to count before it can
			// fill, which is a different shape from collecting one position, and merging it
			// in would mean counting for members that are not sequences.
			var scalars = new List<int>();

			for (var memberIndex = 0; memberIndex < members.Count; memberIndex++)
			{
				var member = members[memberIndex];

				if (member is { Rule: not null, IsSequence: true })
					continue;

				scalars.Add(memberIndex);

				// A sited member has no completed call to point at — its value is built
				// from the spans the site recorded, one pair per callee member.
				if (SiteFor(offset, member) is { } sited)
					for (var part = 0; part < sited.Members.Count; part++)
					{
						file.Line($"var captured{memberIndex}_{part}From = -1;");
						file.Line($"var captured{memberIndex}_{part}To   = -1;");
					}
				else if (member.Rule is not null)
					file.Line($"var captured{memberIndex}At = -1;");
				else
					DeclareMeasure(file, $"captured{memberIndex}", Joined(offset, member), Overlaps(offset, member));
			}

			if (scalars.Count > 0)
			{
				using (file.Block("for (var capturedAt = linkHeads[completedAt]; capturedAt >= 0; capturedAt = linkNexts[capturedAt])"))
				{
					file.Line("var candidate = entries[capturedAt];");
					file.Line();

					// A yielded recovery with a factory produces one scalar, not a one-item array.
					foreach (var plan in _recoveryPlans)
						if (plan.Rule == rule && plan.Recovery.YieldStep && plan.Recovery.Factory is not null)
							foreach (var memberIndex in scalars)
								if (members[memberIndex].Slots.Contains(plan.Slot - offset))
								{
									file.Line($"if (candidate.Kind == ParserEntry.Recovery && candidate.State == {plan.Id} && candidate.CallIndex == completedAt)");
									file.Then($"captured{memberIndex}At = capturedAt;");
								}

					// A slot belongs to one member, so the state that names it is a jump
					// rather than a run of comparisons. The kind is still tested inside:
					// a `Recovery` entry's own state numbering is not a capture slot's, and
					// nothing says the two cannot land on the same number.
					using (file.Block("switch (candidate.State)"))
						foreach (var memberIndex in scalars)
						{
							var member = members[memberIndex];

							// A sited member collects per callee member: each of the
							// site's slots is a case of its own, filled the way a text
							// capture is.
							if (SiteFor(offset, member) is { } sited)
							{
								for (var part = 0; part < sited.Members.Count; part++)
								{
									file.Line($"case {sited.Base + sited.Members[part].Slots[0]}:");

									using (file.Indent())
									{
										using (file.Block("if (candidate.Kind == ParserEntry.Capture && candidate.CallIndex == completedAt)"))
										{
											file.Line($"if (captured{memberIndex}_{part}To < 0)");
											file.Then($"captured{memberIndex}_{part}To = candidate.Value;");
											file.Line($"captured{memberIndex}_{part}From = candidate.Position;");
										}

										file.Line("break;");
									}
								}

								continue;
							}

							foreach (var slot in member.Slots)
								file.Line($"case {offset + slot}:");

							using (file.Indent())
							{
								if (member.Rule is not null)
								{
									// First in list order, which is what breaking out of a
									// walk of its own used to mean.
									file.Line($"if (candidate.Kind == ParserEntry.RuleCapture && candidate.CallIndex == completedAt && captured{memberIndex}At < 0)");
									file.Then($"captured{memberIndex}At = candidate.Position;");
								}
								else
									using (file.Block(
										"if (candidate.Kind == ParserEntry.Capture && candidate.CallIndex == completedAt)"))
										Measure(file, $"captured{memberIndex}", Joined(offset, member), Overlaps(offset, member));

								file.Line("break;");
							}
						}
				}

				file.Line();
			}

			for (var memberIndex = 0; memberIndex < members.Count; memberIndex++)
			{
				var member = members[memberIndex];

				if (member.Rule is not null)
				{
					// A sited member is the callee's one factory over the spans the site
					// recorded — called here, deferred to Accept exactly as a completed
					// call's would have been. A scalar site's witness is its first
					// required span; a collection site's elements are counted and told
					// apart by the boundary capture each one was wrapped in.
					if (SiteFor(offset, member) is { } sited)
					{
						var arguments = new List<string>(sited.Members.Count);

						for (var part = 0; part < sited.Members.Count; part++)
							arguments.Add(
								$"captured{memberIndex}_{part}From < 0 ? " +
								(BorrowedCaptures ? EmptyCapture : sited.Members[part].IsOptional ? "null" : "string.Empty") + " : " +
								Cut(sited.Members[part], $"captured{memberIndex}_{part}From",
									$"captured{memberIndex}_{part}To - captured{memberIndex}_{part}From"));

						var built = $"{_factories[sited.Callee][0].Method}({string.Join(", ", arguments)})";

						if (member.IsSequence)
						{
							MaterializeSitedSequence(file, memberIndex, member, sited, built);

							continue;
						}

						var witness = 0;

						while (sited.Members[witness].IsOptional)
							witness++;

						if (member.IsOptional)
							file.Line(
								$"{_results.Optional(_results.ValueOf(member.Rule))} captured{memberIndex} = " +
								$"captured{memberIndex}_{witness}From < 0 ? " +
								$"default({_results.Optional(_results.ValueOf(member.Rule))}) : {built};");
						else
						{
							file.Line(
								"global::System.Diagnostics.Debug.Assert(" +
								$"captured{memberIndex}_{witness}From >= 0);");
							file.Line($"var captured{memberIndex} = {built};");
						}

						file.Line();

						continue;
					}

					if (member.IsSequence)
					{
						var slots = new List<string>(member.Slots.Count);

						foreach (var slot in member.Slots)
							slots.Add($"candidate.State == {offset + slot}");

						var element = _results.ValueOf(member);
						var recovered = new List<string>();
						var plans     = new List<RecoveryPlan>();

						foreach (var plan in _recoveryPlans)
							if (plan.Rule == rule && plan.Recovery.Factory is not null)
								foreach (var slot in member.Slots)
									if (plan.Slot == offset + slot)
									{
										recovered.Add($"candidate.Kind == ParserEntry.Recovery && candidate.State == {plan.Id}");
										plans.Add(plan);
									}

						var accepted  = $"candidate.Kind == ParserEntry.RuleCapture && candidate.CallIndex == completedAt && ({string.Join(" || ", slots)})";
						var collected = recovered.Count == 0
							? accepted
							: $"({accepted}) || ({string.Join(" || ", recovered)})";

						file.Line($"var captured{memberIndex}Count = 0;");

						using (file.Block(
							$"for (var capturedAt{memberIndex} = linkHeads[completedAt]; capturedAt{memberIndex} >= 0; " +
							$"capturedAt{memberIndex} = linkNexts[capturedAt{memberIndex}])"))
						{
							file.Line($"var candidate = entries[capturedAt{memberIndex}];");
							file.Line($"if ({collected}) captured{memberIndex}Count++;");
						}

						file.Line($"var captured{memberIndex} = {CSharpEmitter.FilledArray(element, $"captured{memberIndex}Count")};");
						file.Line($"var captured{memberIndex}Item = captured{memberIndex}Count;");

						using (file.Block(
							$"for (var capturedAt{memberIndex} = linkHeads[completedAt]; capturedAt{memberIndex} >= 0; " +
							$"capturedAt{memberIndex} = linkNexts[capturedAt{memberIndex}])"))
						{
							file.Line($"var candidate = entries[capturedAt{memberIndex}];");

							using (file.Block($"if ({collected})"))
							{
								if (recovered.Count > 0 && member.Element is not null)
								{
									// Gathered from operands of several types: a rejection's value is in the
									// table of the type its factory makes, and a read element's in its slot's.
									var rejected = $"default({element})!";

									foreach (var plan in Enumerable.Reverse(plans))
										rejected = $"candidate.State == {plan.Id} ? ({element}){ValueFrom(RecoveredType(plan), $"capturedAt{memberIndex}")} : {rejected}";

									file.Line(
										$"captured{memberIndex}[--captured{memberIndex}Item] = " +
										$"candidate.Kind == ParserEntry.Recovery ? {rejected} : " +
										Gathered(offset, member, element, "candidate.Position") + ";");
								}
								else if (recovered.Count > 0)
								{
									file.Line($"var capturedValueAt = candidate.Kind == ParserEntry.Recovery ? capturedAt{memberIndex} : candidate.Position;");
									file.Line(
										$"captured{memberIndex}[--captured{memberIndex}Item] = " +
										ValueFrom(element, "capturedValueAt") + ";");
								}
								else
									file.Line(
										$"captured{memberIndex}[--captured{memberIndex}Item] = " +
										Gathered(offset, member, element, "candidate.Position") + ";");
							}
						}

						file.Line();

						continue;
					}

					var capturedType = _results.ValueOf(member.Rule);

					if (!member.IsOptional)
						file.Line($"global::System.Diagnostics.Debug.Assert(captured{memberIndex}At >= 0);");

					file.Line(member.IsOptional
						? $"{_results.Optional(capturedType)} captured{memberIndex} = captured{memberIndex}At < 0 ? " +
							$"default({_results.Optional(capturedType)}) : " +
							ValueFrom(capturedType, $"captured{memberIndex}At") + ";"
						: $"var captured{memberIndex} = " +
							ValueFrom(capturedType, $"captured{memberIndex}At") + ";");
					file.Line();

					continue;
				}

				CheckMeasured(file, $"captured{memberIndex}", member, rule);

				if (!Joined(offset, member))
				{
					file.Line(
						$"var captured{memberIndex} = captured{memberIndex}From < 0 ? " +
						(BorrowedCaptures ? EmptyCapture : member.IsOptional ? "null" : "string.Empty") + " : " +
						Cut(member, $"captured{memberIndex}From",
							$"captured{memberIndex}To - captured{memberIndex}From") + ";");
					file.Line();

					continue;
				}

				// §7.3: repeated text is the text joined.
				WriteJoin(
					file, $"captured{memberIndex}", member.IsOptional, Overlaps(offset, member),
					"for (var capturedAt = linkHeads[completedAt]; capturedAt >= 0; " +
					"capturedAt = linkNexts[capturedAt])",
					"capturedAt", "completedAt", member.Slots.Select(slot => offset + slot));

				file.Line();
			}

			if (factories.Count == 0)
			{
				file.Line($"{ValueInto(type, "completedAt")} = new {type}(");

				using (file.Indent())
					for (var i = 0; i < members.Count; i++)
						file.Line(
							$"captured{i}{(members[i].IsOptional ? "" : "!")}" +
							(i + 1 < members.Count ? "," : ");"));
			}
			else if (factories.Count == 1 || SameIdentityConstruction(factories))
			{
				// A single construction needs no choice. Neither do alternatives that
				// all return the same typed capture: their factories differ only in source
				// location, and running one still applies Locate exactly once.
				file.Line(
					$"{ValueInto(type, "completedAt")} = " + Offered(factories[0],
					$"{factories[0].Method}({string.Join(", ", FactoryArguments(file, factories[0], members, "completedAt"))})",
					Placed("completed.Position"), "completed.Value - completed.Position") + ";");
			}
			else
			{
				if (firstFactory < 0) ChooseConstruction(file);

				var endFactory = firstFactory < 0
					? factories.Count
					: Math.Min(factories.Count, firstFactory + FactoriesPerPart);

				using (file.Block("switch (chosen)"))
					for (var factoryIndex = Math.Max(0, firstFactory); factoryIndex < endFactory; factoryIndex++)
					{
						var factory = factories[factoryIndex];

						file.Line($"case {factoryIndex}:");

						using (file.Indent())
						{
							file.Line(
								$"{ValueInto(type, "completedAt")} = " + Offered(factory,
								$"{factory.Method}({string.Join(", ", FactoryArguments(file, factory, members, "completedAt"))})",
								Placed("completed.Position"), "completed.Value - completed.Position") + ";");
							file.Line("break;");
						}
					}
			}

			file.Line("break;");
		}
	}

	// A limit on construction alternatives as well as control-flow size: the JIT
	// can reserve distinct span/position temporaries for every switch case, so even
	// an optimized method with hundreds of simple cases pays a large frame per call.
	const int FactoriesPerPart = 64;

	bool SplitConstruction(RuleSymbol rule)
	{
		return ValueRule(rule) >= 0 && !IsExtent(rule) &&
		!(_settings.Reread?.Contains(rule) ?? false) && !_graph.Externals.ContainsKey(rule) &&
		!_graph.Folds.ContainsKey(rule) && _factories[rule].Count > FactoriesPerPart &&
		!SameIdentityConstruction(_factories[rule]);
	}

	string ConstructionPart(RuleSymbol rule, int part)
	{
		return Tag.Named("MaterializeConstruct", $"{_ruleIds[rule]}Part{part}");
	}

	static void ChooseConstruction(Writer file)
	{
		file.Line("var chosen = -1;");

		using (file.Block("for (var chosenAt = linkHeads[completedAt]; chosenAt >= 0; chosenAt = linkNexts[chosenAt])"))
		{
			file.Line("var candidate = entries[chosenAt];");

			using (file.Block("if (candidate.Kind == ParserEntry.Construct && candidate.CallIndex == completedAt)"))
			{
				file.Line("chosen = candidate.State;");
				file.Line("break;");
			}
		}

		file.Line("global::System.Diagnostics.Debug.Assert(chosen >= 0);");
	}

	bool SameIdentityConstruction(IReadOnlyList<Factory> factories)
	{
		var first = factories[0];
		if (first.Members.Count != 1) return false;
		var member = first.Members[0];
		if (member.Rule is null || member.IsSequence || member.IsOptional) return false;
		var type = _results.ValueOf(member.Rule);

		foreach (var factory in factories)
		{
			if (factory.Located != first.Located || factory.Accumulator is not null ||
				factory.Members.Count != 1 ||
				factory.Of is not Node.Construct { How: Construction.Expression expression })
				return false;

			var other = factory.Members[0];

			if (other.Rule is null || other.IsSequence || other.IsOptional || other.Name != member.Name ||
				_results.ValueOf(other.Rule) != type ||
				(expression.Text.Trim() != other.Name && expression.Text.Trim() != "(" + other.Name + ")"))
				return false;
		}
		return true;
	}

	/// <summary>
	/// A collection built from sited elements: count the boundary captures, then walk the
	/// chain once more — reverse write order, so each boundary arrives before the spans of
	/// its own element and after the spans of the one that followed it in the input.
	/// </summary>
	void MaterializeSitedSequence(
		Writer file, int memberIndex, ResultMember member, SitePlan sited, string built)
	{
		var element = _results.ValueOf(member.Rule);

		for (var part = 0; part < sited.Members.Count; part++)
		{
			file.Line($"var captured{memberIndex}_{part}From = -1;");
			file.Line($"var captured{memberIndex}_{part}To   = -1;");
		}

		file.Line($"var captured{memberIndex}Count = 0;");

		using (file.Block(
			$"for (var capturedAt{memberIndex} = linkHeads[completedAt]; capturedAt{memberIndex} >= 0; " +
			$"capturedAt{memberIndex} = linkNexts[capturedAt{memberIndex}])"))
		{
			file.Line($"var candidate = entries[capturedAt{memberIndex}];");
			file.Line(
				"if (candidate.Kind == ParserEntry.Capture && candidate.CallIndex == completedAt && " +
				$"candidate.State == {sited.Boundary}) captured{memberIndex}Count++;");
		}

		file.Line($"var captured{memberIndex} = {CSharpEmitter.FilledArray(element, $"captured{memberIndex}Count")};");
		file.Line($"var captured{memberIndex}Item = captured{memberIndex}Count;");
		file.Line($"var captured{memberIndex}Open = -1;");

		using (file.Block(
			$"for (var capturedAt{memberIndex} = linkHeads[completedAt]; capturedAt{memberIndex} >= 0; " +
			$"capturedAt{memberIndex} = linkNexts[capturedAt{memberIndex}])"))
		{
			file.Line($"var candidate = entries[capturedAt{memberIndex}];");
			file.Line();
			file.Line("if (candidate.Kind != ParserEntry.Capture || candidate.CallIndex != completedAt)");
			file.Then("continue;");
			file.Line();

			using (file.Block("switch (candidate.State)"))
			{
				file.Line($"case {sited.Boundary}:");

				using (file.Indent())
				using (file.Block(""))
				{
					using (file.Block($"if (captured{memberIndex}Open >= 0)"))
					{
						file.Line($"captured{memberIndex}[captured{memberIndex}Open] = {built};");

						for (var part = 0; part < sited.Members.Count; part++)
						{
							file.Line($"captured{memberIndex}_{part}From = -1;");
							file.Line($"captured{memberIndex}_{part}To   = -1;");
						}
					}

					file.Line($"captured{memberIndex}Open = --captured{memberIndex}Item;");
					file.Line("break;");
				}

				for (var part = 0; part < sited.Members.Count; part++)
				{
					file.Line($"case {sited.Base + sited.Members[part].Slots[0]}:");

					using (file.Indent())
					{
						file.Line($"captured{memberIndex}_{part}From = candidate.Position;");
						file.Line($"captured{memberIndex}_{part}To   = candidate.Value;");
						file.Line("break;");
					}
				}
			}
		}

		file.Line($"if (captured{memberIndex}Open >= 0)");
		file.Then($"captured{memberIndex}[captured{memberIndex}Open] = {built};");
		file.Line($"global::System.Diagnostics.Debug.Assert(captured{memberIndex}Item == 0);");
		file.Line();
	}

	/// <summary>
	/// Where each arena slot's innermost mark is, worked out in one pass over what was
	/// accepted (§7.8).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Not incremental like the link tables above it. A guard that materializes mid-parse
	/// does so over an arena the parse is still writing, and marks are the one thing here
	/// whose meaning is where they stand relative to each other — so the whole of it is
	/// walked, which is a pass over an array of ints and is what everything else in this
	/// method already costs.
	/// </para>
	/// <para>
	/// Then a factory that names <c>parserState</c> follows the chain from its own index
	/// instead of scanning: `marks[at]` is the innermost mark standing over `at`, and
	/// `marks[thatMark]` is the one enclosing it, all the way out.
	/// </para>
	/// </remarks>
	void MarkChain(Writer file)
	{
		if (!UsesMarks)
			return;

		file.Line();
		file.Line("var marks   = parser.MaterializationMarks();");
		file.Line("var markTop = -1;");
		file.Line("var markDeep = 0;");
		file.Line("var markMost = 0;");
		file.Line();

		using (file.Block("for (var markAt = 0; markAt < entries.Count; markAt++)"))
		{
			file.Line("var marked = entries[markAt];");
			file.Line();

			using (file.Block("if (marked.Kind == ParserEntry.StateSet)"))
			{
				// Written before `markTop` moves, so the slot holds what encloses this mark
				// rather than the mark itself — which is what makes one array enough.
				file.Line("marks[markAt] = markTop;");
				file.Line("markTop       = markAt;");
				file.Line("if (++markDeep > markMost) markMost = markDeep;");
				file.Line("continue;");
			}

			using (file.Block("if (marked.Kind == ParserEntry.StateEnd)"))
			{
				file.Line("global::System.Diagnostics.Debug.Assert(markTop >= 0);");
				file.Line("markTop = marks[markTop];");
				file.Line("markDeep--;");
			}

			file.Line();
			file.Line("marks[markAt] = markTop;");
		}

		file.Line();
		file.Line($"var markState = new {_graph.State}[markMost];");

		if (ReadsMarks)
			file.Line("var markPlaced = new int[markMost];");
	}

	/// <summary>
	/// The marks standing over one arena slot, outermost first — what a factory that names
	/// <c>parserState</c> is handed.
	/// </summary>
	/// <remarks>
	/// Filled from the back, because following the chain gives the innermost first and a
	/// hook reads the other way: it scans from the end for the nearest value of its own
	/// concern, so the nearest has to be last. Written into one buffer held for the whole
	/// walk rather than a fresh array each time — nothing outlives the call it is passed
	/// to, which is what a span already says.
	/// </remarks>
	string MarksIn(Writer file, string at)
	{
		var name = $"marksAt{_markReads++}";

		file.Line($"var {name}Count = 0;");

		using (file.Block($"for (var {name}Walk = marks[{at}]; {name}Walk >= 0; " +
			$"{name}Walk = marks[{name}Walk])"))
			file.Line($"{name}Count++;");

		file.Line($"var {name}Fill = {name}Count;");

		using (file.Block($"for (var {name}Walk = marks[{at}]; {name}Walk >= 0; " +
			$"{name}Walk = marks[{name}Walk])"))
			file.Line($"markState[--{name}Fill] = {MarkValue($"entries[{name}Walk].State")};");

		return $"new global::System.ReadOnlySpan<{_graph.State}>(markState, 0, {name}Count)";
	}

	/// <summary>Where the marks standing over one arena slot were placed, in the same order: `parserMarks`.</summary>
	/// <remarks>
	/// Walked apart from <see cref="MarksIn"/> because a factory may ask for either without the
	/// other. A position is where the reading under the mark began, in the units of
	/// <c>parserSpan.Start</c>: a token's first character over kinds, not the token's number.
	/// </remarks>
	string MarkPositionsIn(Writer file, string at)
	{
		var name = $"markedAt{_markReads++}";

		file.Line($"var {name}Count = 0;");

		using (file.Block($"for (var {name}Walk = marks[{at}]; {name}Walk >= 0; " +
			$"{name}Walk = marks[{name}Walk])"))
			file.Line($"{name}Count++;");

		file.Line($"var {name}Fill = {name}Count;");

		using (file.Block($"for (var {name}Walk = marks[{at}]; {name}Walk >= 0; " +
			$"{name}Walk = marks[{name}Walk])"))
			file.Line($"markPlaced[--{name}Fill] = {Placed(At($"entries[{name}Walk].Position"))};");

		return $"new global::System.ReadOnlySpan<int>(markPlaced, 0, {name}Count)";
	}

	int _markReads;

	/// <summary>The C# a site's number stands for, as an expression over that number.</summary>
	string MarkValue(string site)
	{
		var switched = new StringBuilder("(");

		// A conditional chain rather than a switch expression: this is C# 8 ground (see
		// .claude/rules/emitted-code.md), and the sites are few — one per `with state`
		// written in the grammar, not one per place a mark is read.
		for (var index = 0; index < _marks.Count; index++)
			switched.Append(index + 1 < _marks.Count
				? $"{site} == {index} ? {_marks[index]} : "
				: _marks[index]);

		return switched.Append(')').ToString();
	}

	/// <summary>
	/// Everything a factory may be handed that is not one of its own captures, in the order
	/// its parameters are written.
	/// </summary>
	/// <remarks>
	/// One list, called from both places a factory is: the ordinary path below and the fold
	/// above, which used to assemble its own and had drifted — it knew about the text and
	/// the span and about none of the three added since. A factory's parameters are written
	/// once, in <c>CSharpEmitter</c>, so what fills them has to be written once too or the
	/// next name added is a call missing an argument in somebody else's build.
	/// <para>
	/// The extent is the application's, not the call's (§4.3): each construction of a fold
	/// is a derivation of the rule, from where the rule began to where that construction was
	/// recorded (the construction entry keeps the position), which is what the readers hand
	/// it. So the base is handed "1" of "1,2,3" and the second step "1,2,3", whether the fold
	/// is walked at acceptance or for a guard before the call has ended.
	/// </para>
	/// </remarks>
	List<string> Supplied(Writer file, Factory factory, string at)
	{
		var arguments = new List<string>();

		// Materialized only where the expression names it. It is the whole of what the
		// application matched, so building it for an expression that never looks at it
		// doubles what a parse allocates — twice the string, for a rule whose value is the
		// capture inside it.
		if (CSharpEmitter.WantsText(_graph, factory))
			arguments.Add(Cut("entries[completedAt].Position", "construct.Position - entries[completedAt].Position"));

		if (CSharpEmitter.TakesSpan(_graph, factory))
			arguments.Add(Span(Placed("entries[completedAt].Position"), "construct.Position - entries[completedAt].Position"));

		if (CSharpEmitter.Asks(_graph, factory, "parserInput"))
			arguments.Add("parserInput");

		if (_graph.Context is not null && CSharpEmitter.Asks(_graph, factory, "context"))
			arguments.Add("context");

		// The marks standing over this construction, outermost first. Built where it is
		// asked for and nowhere else, the same as the text above it: a grammar that places
		// marks and a factory that reads them are two different decisions.
		//
		// Gated on the declaration and not on whether anything places a mark: the parameter
		// is, and the two have to agree. A grammar that declares a state and writes no
		// `with state` hands over nothing, which is what an empty span says.
		if (_graph.State is not null && CSharpEmitter.Asks(_graph, factory, "parserState"))
			arguments.Add(UsesMarks ? MarksIn(file, at) : "default");

		if (_graph.State is not null && CSharpEmitter.Asks(_graph, factory, "parserMarks"))
			arguments.Add(UsesMarks ? MarkPositionsIn(file, at) : "default");

		return arguments;
	}

	/// <summary>
	/// A factory's arguments from the captures walked above — the same list whichever
	/// branch asks for it.
	/// </summary>
	List<string> FactoryArguments(
		Writer file, Factory factory, IReadOnlyList<ResultMember> members, string at)
	{
		var arguments = new List<string>();

		// Materialized only where the expression names it. It is the whole of what the
		// rule matched, so building it for an expression that never looks at it doubles
		// what a parse allocates — twice the string, for a rule whose value is the
		// capture inside it.
		if (CSharpEmitter.WantsText(_graph, factory))
			arguments.Add(Cut("completed.Position", "completed.Value - completed.Position"));

		if (CSharpEmitter.TakesSpan(_graph, factory))
			arguments.Add(Span(Placed("completed.Position"), "completed.Value - completed.Position"));

		if (CSharpEmitter.Asks(_graph, factory, "parserInput"))
			arguments.Add("parserInput");

		if (_graph.Context is not null && CSharpEmitter.Asks(_graph, factory, "context"))
			arguments.Add("context");

		// The marks standing over this construction, outermost first. Built where it is
		// asked for and nowhere else, the same as the text above it: a grammar that places
		// marks and a factory that reads them are two different decisions.
		// Gated on the declaration and not on whether anything places a mark: the parameter
		// is, and the two have to agree. A grammar that declares a state and writes no
		// `with state` hands over nothing, which is what an empty span says.
		if (_graph.State is not null && CSharpEmitter.Asks(_graph, factory, "parserState"))
			arguments.Add(UsesMarks ? MarksIn(file, at) : "default");

		if (_graph.State is not null && CSharpEmitter.Asks(_graph, factory, "parserMarks"))
			arguments.Add(UsesMarks ? MarkPositionsIn(file, at) : "default");

		foreach (var member in factory.Members)
		{
			if (member.Name == "parserText" || member.Name == factory.Accumulator)
				continue;

			for (var memberIndex = 0; memberIndex < members.Count; memberIndex++)
				if (members[memberIndex].Name == member.Name)
				{
					arguments.Add(
						!member.IsOptional && members[memberIndex] is { Rule: not null, IsOptional: true }
							? $"({_results.ValueOf(members[memberIndex].Rule)})captured{memberIndex}!"
							: $"captured{memberIndex}{(member.IsOptional ? "" : "!")}");
					break;
				}
		}

		return arguments;
	}

	/// <summary>
	/// A fold's value: each construction its call recorded applied in order, the base's first
	/// and every step's to the value before it (§4.3).
	/// </summary>
	/// <remarks>
	/// Where a guard in a step names the value so far (<see cref="FoldAsked"/>), each value is
	/// also kept at the construction that built it, and a walk begins after the last one kept:
	/// §3.6 builds a value a guard asks for once and reuses it on acceptance, and a guard in
	/// every step that folded from the base each time would be quadratic in the steps. The
	/// keeping is <c>built</c>'s, so a derivation given up takes its values with it. A fold whose
	/// constructions are built where they are read (<see cref="ContextBuilders"/>) keeps them too,
	/// so that none runs twice. With
	/// <paramref name="soFar"/> the walk is <see cref="FoldSoFar"/>'s, over a call that
	/// has not ended, and hands the value back rather than writing it for the call.
	/// </remarks>
	void MaterializeFold(
		Writer file, RuleSymbol rule, string type, int offset,
		IReadOnlyList<Factory> factories, bool soFar = false)
	{
		var keeps = soFar || FoldAsked(rule) || ContextBuilders.Contains(rule);

		file.Line($"{type} accumulated = default!;");
		file.Line("var hasAccumulated = false;");
		file.Line("var partFrom = completedAt + 1;");

		if (keeps)
		{
			// Newest first: the last value kept is where the walk resumes.
			file.Line("var constructFrom = completedAt + 1;");
			file.Line();

			using (file.Block("for (var keptAt = entries.Count - 1; keptAt > completedAt; keptAt--)"))
			using (file.Block(
				"if (entries[keptAt].Kind == ParserEntry.Construct && entries[keptAt].CallIndex == completedAt && " +
				"built[keptAt])"))
			{
				// A step built where it was read that threw is thrown where the value so far is asked for.
				if (HoldsOrdered)
					file.Line("if (values[keptAt] is Parser_DotGram.Fault held) held.Thrown.Throw();");

				file.Line($"accumulated = {ValueFrom(type, "keptAt")};");
				file.Line("hasAccumulated = true;");
				file.Line("constructFrom = partFrom = keptAt + 1;");
				file.Line("break;");
			}
		}

		// What the steps not yet folded captured, built as a guard's own values are — up to the
		// last construction of the call and not past it: what follows is the step the guard
		// stands in, which the value so far does not use and the guard may yet refuse.
		if (soFar)
		{
			file.Line();
			file.Line("var buildFrom = entries.Count;");
			file.Line("var foldTo    = partFrom;");
			file.Line();

			using (file.Block("for (var lastAt = entries.Count - 1; lastAt >= partFrom; lastAt--)"))
			using (file.Block(
				"if (entries[lastAt].Kind == ParserEntry.Construct && entries[lastAt].CallIndex == completedAt)"))
			{
				file.Line("foldTo = lastAt;");
				file.Line("break;");
			}

			file.Line();

			using (file.Block("for (var capturedAt = partFrom; capturedAt < foldTo; capturedAt++)"))
			{
				file.Line("var captured = entries[capturedAt];");

				using (file.Block(
					"if (captured.Kind == ParserEntry.RuleCapture && captured.CallIndex == completedAt && " +
					"!built[captured.Position])"))
				{
					file.Line("values[captured.Position] = parser;");
					file.Line("buildFrom = global::System.Math.Min(buildFrom, captured.Position);");
				}

				if (HoldsOrdered)
					file.Line(
						"else if (captured.Kind == ParserEntry.RuleCapture && captured.CallIndex == completedAt && " +
						"values[captured.Position] is Parser_DotGram.Fault held) held.Thrown.Throw();");
			}

			file.Line(
				$"if (buildFrom < entries.Count) {Tag.Named("Materialize")}(text, parser, " +
				$"entries{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, buildFrom);");
		}

		file.Line();

		using (file.Block(keeps
			? "for (var constructAt = constructFrom; constructAt < entries.Count; constructAt++)"
			: "for (var constructAt = completedAt + 1; constructAt < entries.Count; constructAt++)"))
		{
			file.Line("var construct = entries[constructAt];");
			file.Line(
				"if (construct.Kind != ParserEntry.Construct || construct.CallIndex != completedAt) continue;");
			file.Line();

			using (file.Block("switch (construct.State)"))
				for (var factoryIndex = 0; factoryIndex < factories.Count; factoryIndex++)
				{
					var factory = factories[factoryIndex];

					file.Line($"case {factoryIndex}:");

					using (file.Indent())
					using (file.Block(""))
					{
						var arguments = Supplied(file, factory, "constructAt");

						// Handed on only where the step named it: a step that does not capture its
						// rule has nothing in its signature to take the value so far (§4.3).
						if (factory.Accumulator is { Length: > 0 })
						{
							file.Line("global::System.Diagnostics.Debug.Assert(hasAccumulated);");
							arguments.Add("accumulated");
						}

						var captured = 0;

						foreach (var member in factory.Members)
						{
							if (member.Name == "parserText" || member.Name == factory.Accumulator)
								continue;

							arguments.Add(MaterializeFoldMember(
								file, rule, member, captured++, offset,
								sequence: member.IsSequence));
						}

						file.Line(
							"accumulated = " + Offered(factory, $"{factory.Method}({string.Join(", ", arguments)})",
								Placed("entries[completedAt].Position"), "construct.Position - entries[completedAt].Position") + ";");
						file.Line("hasAccumulated = true;");

						if (keeps)
						{
							file.Line($"{ValueInto(type, "constructAt")} = accumulated;");
							file.Line("built[constructAt] = true;");
						}

						file.Line("break;");
					}
				}

			file.Line();
			file.Line("partFrom = constructAt + 1;");
		}

		file.Line();
		file.Line("global::System.Diagnostics.Debug.Assert(hasAccumulated);");
		file.Line(soFar ? "return accumulated;" : $"{ValueInto(type, "completedAt")} = accumulated;");
	}

	/// <summary>The rules a guard in a fold step of which names the value so far.</summary>
	readonly Dictionary<RuleSymbol, bool> _foldsAsked = [];

	/// <summary>Whether a guard in one of the rule's fold steps names the value so far.</summary>
	bool FoldAsked(RuleSymbol rule)
	{
		if (!_foldsAsked.TryGetValue(rule, out var asked))
			_foldsAsked[rule] = asked = _graph.Folds.ContainsKey(rule) &&
				NodeWalk.Descendants(_graph.Bodies[rule]).Any(node => GuardAccumulator(rule, node) is not null);

		return asked;
	}

	/// <summary>The rules whose guards call <see cref="FoldSoFar"/>'s method, by the method's name.</summary>
	readonly Dictionary<RuleSymbol, string> _foldsSoFar = [];

	/// <summary>The method a guard in a fold's step calls for the value so far; written by <see cref="WriteFoldsSoFar"/>.</summary>
	/// <remarks>
	/// Named while the engine's states are compiled and written only where the engine is:
	/// a grammar every rule of which the readers take compiles those states all the same.
	/// </remarks>
	string FoldSoFar(RuleSymbol rule)
	{
		Debug.Assert(!_foldsSoFarWritten, "A fold's helper is named before the helpers are written.");

		if (!_foldsSoFar.TryGetValue(rule, out var method))
			_foldsSoFar[rule] = method = Tag.Named("RecognizeFoldSoFar", _ruleIds[rule]);

		return method;
	}

	/// <summary>
	/// The methods guards in fold steps call for the value so far (§3.6, §4.3): the values
	/// the steps before the guard captured built, as a guard's own are, then the fold walked
	/// up to where the parse stands.
	/// </summary>
	void WriteFoldsSoFar()
	{
		if (_foldsSoFarWritten)
			return;

		_foldsSoFarWritten = true;

		foreach (var written in _foldsSoFar)
			WriteFoldSoFar(written.Key, written.Value);
	}

	bool _foldsSoFarWritten;

	void WriteFoldSoFar(RuleSymbol rule, string method)
	{
		var type   = _results.QualifiedOf(rule)!;
		var helper = new Writer(0);

		using (helper.Block(
			$"static {type} {method}({InputType} text, Parser_DotGram parser, " +
			$"ParserArena_DotGram entries{InputParameter}{TokensParameter}{ContextParameter}{ReadingParameter}, int call)"))
		{
			helper.Line("var values = parser.Materialization(entries.Count);");
			DeclareTables(helper);
			helper.Line("var built  = parser.Materialized();");
			helper.Line("var completedAt = call;");

			// The marks are chained over the whole arena, so only for a construction that reads them.
			if (_factories[rule].Any(factory =>
				CSharpEmitter.Asks(_graph, factory, "parserState") || CSharpEmitter.Asks(_graph, factory, "parserMarks")))
			{
				MarkChain(helper);
			}

			MaterializeFold(helper, rule, type, _captureOffsets[rule], _factories[rule], soFar: true);
		}

		_extra.Add(helper.ToString());
	}

	string MaterializeFoldMember(
		Writer file, RuleSymbol rule, ResultMember member, int memberIndex, int offset, bool sequence)
	{
		var slots = new List<string>(member.Slots.Count);

		foreach (var slot in member.Slots)
			slots.Add($"candidate.State == {offset + slot}");

		var kind = member.Rule is null ? "ParserEntry.Capture" : "ParserEntry.RuleCapture";
		var test =
			$"candidate.Kind == {kind} && candidate.CallIndex == completedAt && " +
			$"({string.Join(" || ", slots)})";

		if (sequence)
		{
			var element = member.Rule is null ? "string" : _results.ValueOf(member.Rule);

			file.Line($"var foldCaptured{memberIndex}Count = 0;");

			using (file.Block(
				$"for (var candidateAt = partFrom; candidateAt < constructAt; candidateAt++)"))
			{
				file.Line("var candidate = entries[candidateAt];");
				file.Line($"if ({test}) foldCaptured{memberIndex}Count++;");
			}

			file.Line($"var foldCaptured{memberIndex} = {CSharpEmitter.FilledArray(element, $"foldCaptured{memberIndex}Count")};");
			file.Line($"var foldCaptured{memberIndex}Item = 0;");

			using (file.Block(
				$"for (var candidateAt = partFrom; candidateAt < constructAt; candidateAt++)"))
			{
				file.Line("var candidate = entries[candidateAt];");

				using (file.Block($"if ({test})"))
					file.Line(member.Rule is null
						? $"foldCaptured{memberIndex}[foldCaptured{memberIndex}Item++] = " +
							Cut("candidate.Position", "candidate.Value - candidate.Position") + ";"
						: $"foldCaptured{memberIndex}[foldCaptured{memberIndex}Item++] = " +
							ValueFrom(element, "candidate.Position") + ";");
			}

			return $"foldCaptured{memberIndex}";
		}

		// §7.3 within the step: a text member a repetition inside the step repeats is its
		// pieces joined, measured and joined by the code the walk of an ordinary rule uses,
		// over this step's entries and none of another's.
		if (member.Rule is null && Joined(offset, member))
		{
			var name     = $"foldCaptured{memberIndex}";
			var overlaps = Overlaps(offset, member);
			var walk     = "for (var candidateAt = constructAt - 1; candidateAt >= partFrom; candidateAt--)";

			DeclareMeasure(file, name, joined: true, overlaps);

			using (file.Block(walk))
			{
				file.Line("var candidate = entries[candidateAt];");

				using (file.Block($"if ({test})"))
					Measure(file, name, joined: true, overlaps);
			}

			CheckMeasured(file, name, member, rule);
			WriteJoin(
				file, name, member.IsOptional, overlaps, walk, "candidateAt", "completedAt",
				member.Slots.Select(slot => offset + slot));

			return name + (member.IsOptional ? "" : "!");
		}

		file.Line($"var foldCaptured{memberIndex}At = -1;");

		using (file.Block(
			$"for (var candidateAt = partFrom; candidateAt < constructAt; candidateAt++)"))
		{
			file.Line("var candidate = entries[candidateAt];");

			using (file.Block($"if ({test})"))
				file.Line($"foldCaptured{memberIndex}At = candidateAt;");
		}

		var type = member.Rule is null ? "string" : _results.ValueOf(member.Rule);

		if (!member.IsOptional)
			file.Line($"global::System.Diagnostics.Debug.Assert(foldCaptured{memberIndex}At >= 0);");

		file.Line(member.Rule is null
			? $"var foldCaptured{memberIndex} = foldCaptured{memberIndex}At < 0 ? " +
				(BorrowedCaptures ? EmptyCapture : member.IsOptional ? "null" : "string.Empty") + " : " +
				Cut(
					member,
					$"entries[foldCaptured{memberIndex}At].Position",
					$"entries[foldCaptured{memberIndex}At].Value - " +
					$"entries[foldCaptured{memberIndex}At].Position") + ";"
			: member.IsOptional
				? $"{_results.Optional(type)} foldCaptured{memberIndex} = foldCaptured{memberIndex}At < 0 ? " +
					$"default({_results.Optional(type)}) : " +
					ValueFrom(type, $"entries[foldCaptured{memberIndex}At].Position") + ";"
				: $"var foldCaptured{memberIndex} = " +
					ValueFrom(type, $"entries[foldCaptured{memberIndex}At].Position") + ";");

		return $"foldCaptured{memberIndex}{(member.IsOptional ? "" : "!")}";
	}

	/// <summary>
	/// §7.3's join of a text member's pieces, into a local called <paramref name="name"/>, once a
	/// walk has measured them into <c>{name}From</c>, <c>{name}To</c> and <c>{name}Length</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The span where the span is the join. Turns of a repetition that has nothing else in it
	/// are adjacent, and then the pieces measure exactly the distance between the first start
	/// and the last end — one slice and one string, which is what this cost before it was
	/// right. Where they do not tile, what stands between them is not part of the value, and
	/// the pieces are copied out in reading order instead.
	/// </para>
	/// <para>
	/// Written once for the two that read a joined member: the walk at the end, over the
	/// completed call's links, and a guard, over the arena from its end back to the call (§3.6:
	/// the guard is handed the value the construction is). The pieces are measured before by
	/// <see cref="DeclareMeasure"/>, <see cref="Measure"/> and <see cref="CheckMeasured"/>. <paramref name="walk"/> visits the
	/// pieces newest first, naming the entry's index <paramref name="at"/>, so the buffer is
	/// filled from its end; <paramref name="owner"/> is the call the pieces were captured in.
	/// Where they can <paramref name="overlaps"/>, the sum of their lengths says nothing about
	/// gaps, and the measure kept whether each piece ended where the next began instead.
	/// </para>
	/// </remarks>
	void WriteJoin(
		Writer file, string name, bool optional, bool overlaps, string walk, string at, string owner, IEnumerable<int> states)
	{
		file.Line($"{(BorrowedCaptures ? CaptureSpanType : "string" + (optional ? "?" : ""))} {name};");
		file.Line();
		file.Line($"if ({name}From < 0)");
		file.Then($"{name} = {(BorrowedCaptures ? EmptyCapture : optional ? "null" : "string.Empty")};");
		file.Line(
			overlaps
				? $"else if ({name}Tiles)"
				: $"else if ({name}To - {name}From == {name}Length)");
		file.Then(
			$"{name} = " +
			Cut($"{name}From", $"{name}Length") + ";");

		using (file.Block("else"))
		{
			// The walk runs backwards, so over characters the buffer is filled from
			// its end. Over kinds it cannot be a buffer at all: `Length` counts
			// positions, and over kinds a position is a token — what a piece is
			// worth in characters is somewhere else entirely. The pieces are cut
			// whole and put in front of what is already there, which is the same
			// reading order for a fraction of a percent of the captures.
			if (OverKinds)
			{
				file.Line(
					$"var {name}Built = new global::System.Text.StringBuilder();");
			}
			else
			{
				file.Line($"var {name}Chars = new {(BufferedBytes ? "byte" : "char")}[{name}Length];");
				file.Line($"var {name}At    = {name}Length;");
			}

			file.Line();

			using (file.Block(walk))
			{
				file.Line($"var candidate = entries[{at}];");
				file.Line();
				file.Line(
					"if (candidate.Kind != ParserEntry.Capture || " +
					$"candidate.CallIndex != {owner})");
				file.Then("continue;");
				file.Line();
				file.Line(
					"if (" +
					string.Join(
						" && ",
						states.Select(state => $"candidate.State != {state}")) +
					")");
				file.Then("continue;");
				file.Line();
				file.Line($"var {name}Piece = candidate.Value - candidate.Position;");
				file.Line();

				if (OverKinds)
				{
					file.Line(
						$"{name}Built.Insert(0, " +
						Cut("candidate.Position", $"{name}Piece") + ");");
				}
				else
				{
					file.Line($"{name}At -= {name}Piece;");
					file.Line(
						$"text.Slice(candidate.Position, {name}Piece).CopyTo(" +
						$"new global::System.Span<{(BufferedBytes ? "byte" : "char")}>({name}Chars, " +
						$"{name}At, {name}Piece));");
				}
			}

			file.Line();
			file.Line(
				OverKinds
					? $"{name} = {name}Built.ToString();"
					: BorrowedCaptures ? $"{name} = {name}Chars;" : $"{name} = new string({name}Chars);");
		}
	}

	/// <summary>
	/// The locals a text member is measured into: where its first piece begins, where its last
	/// ends, and — where a repetition repeats it — how long its pieces are together.
	/// </summary>
	/// <remarks>
	/// A member a repetition repeats is measured as well as bounded: the pieces tell the span
	/// whether it is the text, and if it is not they are what the text is made of. Written once
	/// for the walk at the end and a guard, which measure the same pieces newest first. Pieces
	/// that can overlap (<see cref="Overlaps"/>) are also asked, pair by pair, whether they tile.
	/// </remarks>
	void DeclareMeasure(Writer file, string name, bool joined, bool overlaps = false)
	{
		file.Line($"var {name}From = -1;");
		file.Line($"var {name}To   = -1;");

		if (joined)
			file.Line($"var {name}Length = 0;");
		if (overlaps)
			file.Line($"var {name}Tiles  = true;");
	}

	/// <summary>One piece, <c>candidate</c>, measured into the locals <see cref="DeclareMeasure"/> declared.</summary>
	/// <remarks>Newest first: the first piece seen is the last read, and says where the text ends.</remarks>
	void Measure(Writer file, string name, bool joined, bool overlaps = false)
	{
		file.Line($"if ({name}To < 0)");
		file.Then($"{name}To = candidate.Value;");

		// Newest first, so the piece read after this one began at `From`.
		if (overlaps)
		{
			file.Line($"else if (candidate.Value != {name}From)");
			file.Then($"{name}Tiles = false;");
		}

		file.Line($"{name}From = candidate.Position;");

		if (joined)
			file.Line($"{name}Length += candidate.Value - candidate.Position;");
	}

	/// <summary>A span that arrives inside out, said in a debug build.</summary>
	/// <remarks>
	/// A span that arrives inside out is a generator bug, and the debug build says whose it is
	/// instead of throwing an index exception out of a line number nobody can read. Found the
	/// hard way: a reopened capture's start once survived backtracking in a local, and the
	/// report was ArgumentOutOfRangeException at generated line 34853.
	/// </remarks>
	void CheckMeasured(Writer file, string name, ResultMember member, RuleSymbol rule)
	{
		file.Line("#if DEBUG");
		file.Line(
			$"if ({name}From >= 0 && {name}To < {name}From)");
		file.Then(
			"throw new global::System.InvalidOperationException(" +
			$"\"DotGram invariant: capture '{Escape(member.Name)}' of rule " +
			$"'{Escape(Spoken(rule).Name)}' has its end before its start (\" + " +
			$"{name}From.ToString() + \"..\" + {name}To.ToString() + " +
			"\"). This is a generator defect; please report the grammar.\");");
		file.Line("#endif");
	}
}
