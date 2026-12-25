using System;

using DotGram.Sql.Ast;

namespace DotGram.Sql;

public static partial class SqlWriter
{
	sealed partial class Text
	{
		/// <summary>Whether the text is for PostgreSQL.</summary>
		bool postgreSql => dialect == SqlDialect.PostgreSql;

		/// <summary>
		/// PostgreSQL's own expressions (SqlAst.PostgreSql.cs): an operator called by name, a quantified operation over
		/// an array, and <c>IS DOCUMENT</c>, each refused for any other reading, which has no text for it. Answers
		/// false for every other node.
		/// </summary>
		bool TryPutPostgreSql(Expression expression)
		{
			switch (expression)
			{
				case Expression.OperatorCall call:
					OnlyPostgreSql(call);

					// A prefix operator takes its operand above the operator level, `|/ 25 + 11` but `(@ a) ~ b`; an infix one is left-associative.
					if (call.Left is { } left)
						PutOperand(left, PostgreSqlTightness.Operator);

					PutOperatorName(call.Operator, call.OperatorKeyword, false);
					PutOperand(call.Right, call.Right is Expression.OperatorCall { Left: null } ? PostgreSqlTightness.Operator : PostgreSqlTightness.Operator + 1);
					return true;

				case Expression.QuantifiedOperation quantified:
					OnlyPostgreSql(quantified);
					PutOperand(quantified.Left, PostgreSqlTightness.Operator);

					switch (quantified.Operator)
					{
						case QuantifiedOperator.Comparison comparison:
							Word(Comparison(comparison.Operator));
							break;

						case QuantifiedOperator.Like like:
							PutNot(like.Not);
							Word(like.Kind switch { LikeKind.Like => "LIKE", LikeKind.ILike => "ILIKE", _ => throw Misplaced(like, "Kind", "that no quantified operation takes: LIKE and ILIKE only") });
							break;

						case QuantifiedOperator.Named named:
							PutOperatorName(named.Operator, named.OperatorKeyword, true);
							break;

						default:
							throw Unwritten(quantified.Operator);
					}

					Word(QuantifierWord(quantified, quantified.Quantifier, quantified.QuantifierSpelling));

					// The array stands in brackets of its own; a subquery brings its own.
					if (quantified.Right is Expression.Subquery subquery)
					{
						PutSubquery(subquery.Query);
					}
					else
					{
						Call();
						PutExpression(quantified.Right);
						Close();
					}

					return true;

				case Expression.IsDocument document:
					OnlyPostgreSql(document);
					PutOperand(document.Value, PostgreSqlTightness.Tested);
					Word("IS");
					PutNot(document.Not);
					Word("DOCUMENT");
					return true;

				default:
					return false;
			}
		}

		/// <summary>A node only PostgreSQL reads is refused for any other reading, which has no text for it.</summary>
		void OnlyPostgreSql(ISqlNode node)
		{
			if (!postgreSql)
				throw Misplaced(node, "Kind", "that only PostgreSQL reads: " + node.GetType().Name + " has no text in another reading");
		}

		/// <summary>Whether a plain name is the word of a date, a time, a timestamp or an interval literal.</summary>
		static bool ReadsAsDateOrInterval(Identifier word)
		{
			return word is { Style: IdentifierStyle.Regular, UnicodeEscape: null }
				&& (word.Text.Equals("date", StringComparison.OrdinalIgnoreCase) || word.Text.Equals("time", StringComparison.OrdinalIgnoreCase)
					|| word.Text.Equals("timestamp", StringComparison.OrdinalIgnoreCase) || word.Text.Equals("interval", StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>
		/// PostgreSQL: Constants of Other Types. A type and its constant's quoted text, <c>INT '1'</c>. A type no constant
		/// begins with is refused — a set, an array, which the server refuses there — and so is one whose constant reads
		/// back as another record: a date, a time or a timestamp with no precision and no zone is a
		/// <see cref="LiteralValue.DateTime"/>, an interval with no precision a <see cref="LiteralValue.Interval"/>.
		/// </summary>
		void PutTyped(LiteralValue.Typed typed)
		{
			OnlyPostgreSql(typed);

			switch (typed.Type)
			{
				case DataType.SetOf:
					throw Misplaced(typed, "Type", "that is a SETOF, which no constant's type is");

				case DataType.Array:
					throw Misplaced(typed, "Type", "that is an array, which PostgreSQL does not read before a constant's text");

				case DataType.Interval { Qualifier: not null } or DataType.Interval { Precision: null }:
					throw Misplaced(typed, "Type", "that is an interval with a qualifier or no precision, which reads back as LiteralValue.Interval");

				case DataType.DateTime { Precision: null, TimeZone: null } or DataType.DateTime { Precision: null, TimeZoneOmitted: true }:
					throw Misplaced(typed, "Type", "that is a date, a time or a timestamp with no precision and no zone, which reads back as LiteralValue.DateTime");

				// A type by the plain name of one of those: `date 'x'` is the date literal, whatever node named the type.
				case DataType.Named { Arguments.Count: 0, Name: [var named] } when ReadsAsDateOrInterval(named):
					throw Misplaced(typed, "Type", $"named {named.Text}, which before a string reads back as LiteralValue.DateTime or LiteralValue.Interval");

				case DataType.UserDefined { Name: [var named] } when ReadsAsDateOrInterval(named):
					throw Misplaced(typed, "Type", $"named {named.Text}, which before a string reads back as LiteralValue.DateTime or LiteralValue.Interval");
			}

			PutType(typed.Type);
			Word(ConstantText(typed, typed.Spelling, typed.Text));
		}

		/// <summary>
		/// An operator by its symbol, or by name in <c>OPERATOR(schema.op)</c>; a bare one may not be qualified, and its symbol
		/// is one the grammar reads as an operator by name — not a run no operator token holds, and not a symbol the grammar
		/// reads as the standard's node (`+`, `=`, `||`), which would read back as that node. A quantified form reads the
		/// arithmetic symbols by name too, `a + ANY (…)`, and refuses the comparisons alone, which are its own records.
		/// </summary>
		void PutOperatorName(QualifiedName name, bool keyword, bool quantified, bool any = false)
		{
			if (name.Count == 0)
				throw Misplaced(name, "Count", "of no parts: an operator has a symbol");

			if (keyword)
			{
				Word("OPERATOR");
				Call();
				PutName(name);
				Close();
				return;
			}

			if (name.Count != 1)
				throw Misplaced(name, "Count", "above one on an operator written bare: a qualified operator is written OPERATOR(schema.op)");

			var symbol = name[0].Text;
			// An exclusion's operator is any_operator: every symbol, the comparisons and the arithmetic among them.
			var own    = any ? false
				: quantified
				? symbol is "=" or "<>" or "!=" or "<" or ">" or "<=" or ">=" or "=>"
				: symbol == "||" || !PostgreSql.Nodes.IsOperator(symbol);

			if (symbol.Length == 0 || own || !PostgreSql.Nodes.IsOperatorRun(symbol))
				throw Misplaced(name, "Text", "that PostgreSQL does not read as an operator by name here: a symbol of the standard's own nodes, or no run of operator characters");

			Word(symbol);
		}
	}
}
