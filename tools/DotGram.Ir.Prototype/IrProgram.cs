using System;
using System.Globalization;
using System.Text;

using DotGram.Grammar.Ir;

namespace DotGram.Ir.Prototype;

/// <summary>A grammar as functions, the host fragments they call and the names of what they expect.</summary>
sealed class IrProgram
{
	public List<IrFunction> Functions { get; } = [];
	public List<IrFragment> Fragments { get; } = [];
	public List<string>     Expected  { get; } = [];

	/// <summary>
	/// What each set holds, by the same number as <see cref="Expected"/>: the items the generated C# parser keeps of it,
	/// as it keeps them — a rule's own words and a guard marked as it marks them — which a refusal's message is said in.
	/// </summary>
	public List<IReadOnlyList<string>> ExpectedItems { get; } = [];

	/// <summary>The expected sets that are a guard's: said once at a place however often the guard is asked there.</summary>
	public HashSet<int> Guarding { get; } = [];

	/// <summary>A function per publication, by the publication's method name: the whole input, read as the rule.</summary>
	public Dictionary<string, IrFunction> Entries { get; } = new(StringComparer.Ordinal);

	/// <summary>How many statements and expressions the functions hold.</summary>
	public int NodeCount { get; set; }

	/// <summary>How many graph nodes were met, and how many of them had no lowering.</summary>
	public int GraphNodes { get; set; }

	public int UnsupportedNodes { get; set; }

	/// <summary>How many choices and repetitions the lowering asked the plan about, and how many of them the plan had no answer for.</summary>
	public int PlanAsked { get; set; }

	public int PlanMisses { get; set; }

	/// <summary>How many places that record a refusal the lowering asked the plan about, the places the plan holds that it did not read among them.</summary>
	public int SitesAsked { get; set; }

	/// <summary>
	/// How many of those the plan had no answer for, or held an answer the lowering does not read: a place of
	/// a kind it does not lower is said otherwise than the generated reader says it (<see cref="UnreadKinds"/>).
	/// </summary>
	public int SiteMisses { get; set; }

	/// <summary>The places the plan holds and the lowering did not read, by their kind.</summary>
	public SortedDictionary<string, int> UnreadKinds { get; } = new(StringComparer.Ordinal);

	/// <summary>
	/// The places the lowering read, by their kind, and a door that says something below its fewest turns
	/// apart (<c>DoorSite short</c>): which kinds the fixtures reach.
	/// </summary>
	public SortedDictionary<string, int> ReadKinds { get; } = new(StringComparer.Ordinal);

	/// <summary>
	/// How many repetitions the plan left without a way that the lowering opened all the same: a turn
	/// past the fewest that can fail after a decision of its own is read again with that decision moved
	/// before it is given up, and the tree has no such reading but the repetition's own way.
	/// </summary>
	public int Reopened { get; set; }

	/// <summary>How many turns and alternatives are read again in place over their own decisions (<see cref="IrStmt.Repeat.Retries"/>, <see cref="IrStmt.Choice.Retries"/>).</summary>
	public int Retrying { get; set; }

	/// <summary>How many loops that ask for another reading the plan had no single answer for, whether they stop building: those build throughout.</summary>
	public int DeferralMisses { get; set; }

	public Dictionary<string, int> UnsupportedKinds { get; } = new(StringComparer.Ordinal);

	/// <summary>The functions one to a paragraph, a statement to a line.</summary>
	public string Dump(bool fragmentTexts = true)
	{
		var text = new StringBuilder();

		foreach (var function in Functions)
		{
			text.Append(function.Name).Append(function.Decides ? " (decides)" : "").Append(":\n");
			Write(function.Body, 1);
		}

		return text.ToString();

		// A set by its number; a place that records nothing, or names nothing, says so.
		string Said(int expected)
		{
			return expected >= 0 ? Expected[expected] : expected == IrStmt.Nothing ? "(nothing)" : "(unrecorded)";
		}

		void Write(IrStmt stmt, int depth)
		{
			text.Append(' ', depth * 2).Append(stmt.GetType().Name);

			switch (stmt)
			{
				case IrStmt.Scope scope:      text.Append(' ').Append(string.Join(" ", scope.Slots)); break;
				case IrStmt.MatchSet set:     text.Append(' ').Append(Said(set.Expected)); break;
				case IrStmt.MatchText lit:    text.Append(' ').Append(Said(lit.Run is { } run ? run.All : lit.Expected)).Append(lit.Run is null ? "" : " (run)"); break;
				case IrStmt.MatchSame same:   text.Append(' ').Append(same.From).Append("..").Append(same.To); break;
				case IrStmt.Call call:        text.Append(' ').Append(call.Target.Name).Append(call.Into is null ? "" : (call.Appends ? " +> " : " -> ") + call.Into); break;
				case IrStmt.Choice choice:    text.Append(choice.Resumable ? " resumable" : ""); break;
				case IrStmt.Repeat repeat:    text.Append(' ').Append(Show(repeat.Min)).Append("..").Append(repeat.Max is null ? "*" : Show(repeat.Max)).Append(repeat.Resumable ? " resumable" : ""); break;
				case IrStmt.Look look:        text.Append(look.IsPositive ? " positive" : " negative"); break;
				case IrStmt.Assign assign:    text.Append(' ').Append(assign.Slot).Append(" = ").Append(Show(assign.Value)); break;
				case IrStmt.Append append:    text.Append(' ').Append(append.List).Append(" += ").Append(Show(append.Value)); break;
				case IrStmt.Guard guard:      text.Append(' ').Append(guard.Fragment.Name).Append('(').Append(string.Join(", ", guard.Arguments.Select(Show))).Append(')').Append(fragmentTexts ? " " + guard.Fragment.Text : ""); break;
				case IrStmt.Construct build:  text.Append(' ').Append(build.Into).Append(" = ").Append(build.Fragment.Name).Append('(').Append(string.Join(", ", build.Arguments.Select(Show))).Append(')').Append(fragmentTexts ? " " + build.Fragment.Text : ""); break;
				case IrStmt.Opaque none:      text.Append(' ').Append(none.What); break;
			}

			text.Append('\n');

			foreach (var child in stmt.Children)
				Write(child, depth + 1);
		}
	}

	public static string Show(IrExpr expr)
	{
		return expr switch
		{
			IrExpr.Position         => "p",
			IrExpr.Slot slot        => slot.Of.ToString(),
			IrExpr.Text text        => "text(" + text.From + "..p)",
			IrExpr.Items items      => "items(" + items.Of + ")",
			IrExpr.Number number    => number.Value.ToString(CultureInfo.InvariantCulture),
			IrExpr.Length length    => "length(" + length.From + ".." + length.To + ")",
			_                       => throw new ArgumentOutOfRangeException(nameof(expr)),
		};
	}
}
