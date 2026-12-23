using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace DotGram.ExpressionLanguage;

// A switch expression whose arms meet in no type of their own, standing where a target type
// will say what it is.
//
// `tag switch { 1 => new Field<long>(…), 2 => new Field<decimal>(…), _ => null }` has no
// natural type: no arm converts to another. C# reads it anyway wherever the place it stands in
// says what is wanted — the return of the lambda, an argument, the variable assigned to — and
// converts every arm to that. So the switch arrives unbuilt, and builds itself once the target
// is known.
//
// It is an `Expression` for the reason [[Unbuilt]] is one: applicability, the weighing of one
// candidate against another and every conversion take expressions, and a second kind of operand
// beside them would mean a second path through each.

public static partial class ExpressionParser
{
	/// <summary>A value with no type of its own, waiting for the place it stands in to give it one.</summary>
	/// <remarks>
	/// Two things are: a switch whose arms meet in no type (<see cref="Untargeted"/>) and a
	/// `new(…)` that leaves its type out (<see cref="Unmade"/>). Both are built by
	/// <see cref="Implicitly"/> against whatever they are converted to, and both are refused,
	/// each in its own words, where nothing ever converts them.
	/// </remarks>
	[RequiresUnreferencedCode(Trimming)]
	[RequiresDynamicCode(Aot)]
	internal abstract class Targetless : Expression
	{
		public sealed override ExpressionType NodeType => ExpressionType.Extension;

		public sealed override Type Type => typeof(object);

		/// <summary>Never: what it reduces to depends on what it is being converted to.</summary>
		public sealed override bool CanReduce => false;

		/// <summary>Whether it converts to that type, which is what makes it buildable there.</summary>
		/// <remarks>
		/// Kept for the last type asked. A node of this kind asks the nodes inside it the same
		/// question, and where those are of this kind too the question goes all the way down: a
		/// conditional whose branches meet in no type is one of these, and `b ? 1 : b ? 1 : … : b`
		/// asked its whole nest again at every level as each one was built — the square of the nest
		/// in time. The answer is a function of the node and the type alone, and a node lives for one
		/// reading on one thread.
		/// </remarks>
		public bool Builds(Type target)
		{
			// The question goes down the nest by way of Answers, which C# dispatches, and a nest of
			// these is as deep as the text: so it checks the stack, as every walk the text can make
			// deep does (WalkStack).
			if (!WalkStack.Enough())
				return WalkStack.Deeper((node: this, target), static state => state.node.Builds(state.target));

			if (target is not null && ReferenceEquals(target, _asked))
				return _answer;

			var answer = Answers(target!);

			_answer = answer;
			_asked  = target;

			return answer;
		}

		/// <summary>What <see cref="Builds"/> answers, worked out.</summary>
		protected abstract bool Answers(Type target);

		/// <summary>The type <see cref="Builds"/> was last asked about, and its answer.</summary>
		Type? _asked;
		bool  _answer;

		/// <summary>What it is, built as that type.</summary>
		/// <remarks>
		/// Building one builds what it holds, which may be another of these, as deep as the text nests
		/// them: so the stack is checked here, once for every kind, before <see cref="Formed"/>.
		/// </remarks>
		public Expression Built(Type target)
		{
			if (!WalkStack.Enough())
				return WalkStack.Deeper((node: this, target), static state => state.node.Built(state.target));

			return Formed(target);
		}

		/// <summary>What <see cref="Built"/> answers, worked out.</summary>
		protected abstract Expression Formed(Type target);

		/// <summary>What it is refused with where nothing gave it a type.</summary>
		public abstract InvalidOperationException Refusal();

		/// <summary>Whether a tree still holds one, anywhere in it.</summary>
		internal static Targetless? Remains(Expression tree)
		{
			var finder = new Finder();

			finder.Visit(tree);

			return finder.Found;
		}

		/// <summary>A walk that stops looking once it has seen one.</summary>
		/// <remarks>
		/// Its own <c>VisitExtension</c>, since the base one reduces the node to look inside it,
		/// and this one cannot be reduced.
		/// </remarks>
		sealed class Finder : ExpressionVisitor
		{
			public Targetless? Found { get; private set; }

			public override Expression? Visit(Expression? node)
			{
				// As deep as the tree, which is as deep as the text.
				if (!WalkStack.Enough())
					return WalkStack.Deeper((finder: this, node), static state => state.finder.Visit(state.node));

				return Found is not null ? node : base.Visit(node);
			}

			protected override Expression VisitExtension(Expression node)
			{
				if (node is Targetless targetless)
				{
					Found = targetless;

					return node;
				}

				return base.VisitExtension(node);
			}
		}
	}

	/// <summary>A switch expression waiting for the type its arms are to be converted to.</summary>
	/// <remarks>
	/// <para>
	/// It never reaches a tree. <see cref="Implicitly"/> builds it against whatever it is being
	/// converted to, so what anything outside these two files sees is an ordinary
	/// <c>SwitchExpression</c> — which matters, because a visitor written elsewhere would not
	/// know this node.
	/// </para>
	/// <para>
	/// <see cref="Type"/> has to answer something and the truth is that it has none, so it says
	/// <c>object</c>: the nearest thing to "some type, not settled". Everything that would be
	/// misled by that asks <see cref="Typed"/> first, exactly as it does for a lambda.
	/// </para>
	/// </remarks>
	[RequiresUnreferencedCode(Trimming)]
	[RequiresDynamicCode(Aot)]
	internal sealed class Untargeted : Targetless
	{
		public Untargeted(Expression value, Arm[] arms, Expression left, Expression right)
		{
			_value = value ?? throw new ArgumentNullException(nameof(value));
			_arms  = arms  ?? throw new ArgumentNullException(nameof(arms));
			_left  = left;
			_right = right;
		}

		readonly Expression _value;
		readonly Arm[]      _arms;
		readonly Expression _left;
		readonly Expression _right;

		/// <summary>Whether every arm converts to that type, which is what makes it buildable there.</summary>
		protected override bool Answers(Type target)
		{
			if (target is null || target == typeof(void))
				return false;

			foreach (var arm in _arms)
				if (!Converts(arm.Body, target))
					return false;

			return true;
		}

		/// <summary>The switch this is, every arm converted to that type.</summary>
		protected override Expression Formed(Type target)
		{
			if (target is null)
				throw new ArgumentNullException(nameof(target));

			foreach (var arm in _arms)
				if (!Converts(arm.Body, target))
					throw new InvalidOperationException(
						$"A switch arm worth '{Shown(arm.Body)}' does not convert to '{target.Name}', " +
						"which is what the place this switch stands in asks for.");

			return Switched(_value, _arms, target);
		}

		/// <summary>What this would have been refused with, had nothing ever asked for a type.</summary>
		/// <remarks>
		/// Kept from where the arms were weighed, so that a text with no target is refused in
		/// the same words it was refused in before there was any target typing at all — naming
		/// the two arms that meet in nothing rather than the whole switch.
		/// </remarks>
		public override InvalidOperationException Refusal()
		{
			return new InvalidOperationException(
				"Type of switch expression cannot be determined because there is no implicit " +
				$"conversion between '{Shown(_left)}' and '{Shown(_right)}'.");
		}
	}
}
