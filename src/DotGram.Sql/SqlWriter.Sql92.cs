using System;

using DotGram.Sql.Ast;

namespace DotGram.Sql;

public static partial class SqlWriter
{
	sealed partial class Text
	{
		/// <summary>
		/// SQL-92's nodes (SqlAst.Sql92.cs): a bit string type and a bit string literal. Answers false for every
		/// other node. A union join is written by <see cref="PutUnionJoin"/>, from the join's own arm.
		/// </summary>
		bool TryPutSql92(ISqlNode node)
		{
			switch (node)
			{
				case DataType.BitString bits:
					PutTypeName(bits, bits.Kind switch
					{
						BitStringTypeKind.Bit        => "BIT",
						BitStringTypeKind.BitVarying => "BIT VARYING",
						_                            => throw NoText(bits.Kind),
					});

					if (bits.Length is { } length)
					{
						Call();
						Number(length);
						Close();
					}

					return true;

				case LiteralValue.BitString bits:
					if (transactSql)
						throw Misplaced(bits, "Text", "that T-SQL does not read: it has no bit string");

					// X'…' is PostgreSQL's bit string and the standard's binary string: written for another reading it would come back as the other.
					if (bits.Hexadecimal && !postgreSql)
						throw Misplaced(bits, "Hexadecimal", "which only PostgreSQL reads as a string of bits; the standard reads X'…' as a binary string");

					// PostgreSQL checks the digits after the syntax, which reads any character but a quote, and holds hex digits in
					// capitals; SQL-92 reads bits alone.
					if (postgreSql ? bits.Text.IndexOfAny(NoBitText) >= 0 || bits.Hexadecimal && bits.Text.IndexOfAny(SmallHexits) >= 0 : !Bits(bits.Text))
						throw Misplaced(bits, "Text", postgreSql ? "with a quote, a zero character or a hex digit in small letters" : "that is not bits");

					Word(Spelled(bits.Spelling, QuotedText.Bits(dialect, bits.Spelling?.Written ?? "", out var hexadecimal, out _) is { } read && hexadecimal == bits.Hexadecimal ? read : null, bits.Text)
						?? (bits.Hexadecimal ? "X'" : "B'") + bits.Text + "'");
					return true;

				default:
					return false;
			}
		}

		static readonly char[] NoBitText   = ['\'', '\0'];
		static readonly char[] SmallHexits = ['a', 'b', 'c', 'd', 'e', 'f'];

		static bool Bits(string text)
		{
			foreach (var c in text)
			{
				if (c is not ('0' or '1'))
					return false;
			}

			return true;
		}

		/// <summary>
		/// <c>UNION JOIN</c> between a join's two sources. It joins on nothing and is neither natural nor outer, and
		/// takes no partitioning and no hint, so each of those is refused rather than dropped.
		/// </summary>
		void PutUnionJoin(TableSource.Join join)
		{
			if (join.Specification is not null)
				throw Misplaced(join, "Specification", "on a union join");

			if (join.Natural)
				throw Misplaced(join, "Natural", "on a union join");

			if (join.OuterKeyword)
				throw Misplaced(join, "OuterKeyword", "on a union join");

			if (join.LeftPartition is not null || join.RightPartition is not null)
				throw Misplaced(join, "a partitioning", "on a union join");

			if (join.Hint is not null)
				throw Misplaced(join, "Hint", "on a union join");

			Word("UNION JOIN");
		}
	}
}
