using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.QueryLanguage;

using LinqToDB;
using LinqToDB.Data;

namespace QlAssocProbe;

static class Followup
{
	const string Text = "from PRReview where Scale > 2 || Author == 'ann' order by Scale desc, Author select NodeID, Scale, Author";

	static QlEntityBuilder<IDataContext, Node> Entity(QlModelBuilder<IDataContext> builder)
	{
		return builder.Entity("PRReview", db => db.GetTable<Node>().Where(n => n.NodeTypeID == 12)).Column(n => n.NodeID);
	}

	static void Try(string label, Action build)
	{
		try
		{
			build();
			Console.WriteLine($"--- {label}: accepted");
		}
		catch (Exception e)
		{
			Console.WriteLine($"--- {label}: REFUSED {e.GetType().Name}: {e.Message}");
		}
	}

	public static void Run(DataConnection db)
	{
		Console.WriteLine("===== 1. nullable lift");

		{
			var b = new QlModelBuilder<IDataContext>();
			Entity(b).Column("Scale", n => (int?)n.Value(5)!.IntValue).Column("Big", n => (bool?)n.Value(5)!.BoolValue).Column("Amount", n => (decimal?)n.Value(5)!.NumberValue).Column("Author", n => n.Value(6)!.TextValue);
			var m = b.Build();
			Program.Run(db, "QL (int?)Value(5).IntValue, (bool?)BoolValue, Amount", () => m.QueryData(db, "from PRReview where Scale > 2 || Author == 'ann' || Big == null order by Scale desc, Author select NodeID, Scale, Big, Amount, Author"));
		}

		{
			var b = new QlModelBuilder<IDataContext>();
			Entity(b).Column("Scale", n => n.Value(5)!.IntValue).Column("Author", n => n.Value(6)!.TextValue);
			var m = b.Build();
			Program.Run(db, "QL Value(5).IntValue WITHOUT the cast", () => m.QueryData(db, Text));
		}

		Try("(int?)n.Value(5)!.NumberValue (decimal? -> int?, not a lift)", () => Entity(new QlModelBuilder<IDataContext>()).Column("Scale", n => (int?)n.Value(5)!.NumberValue));
		Try("(long?)n.Value(5)!.IntValue (int -> long?, not a lift)", () => Entity(new QlModelBuilder<IDataContext>()).Column("Scale", n => (long?)n.Value(5)!.IntValue));

		Console.WriteLine("===== 2. captured argument (QL_PROBE_PASS_CAPTURED=" + (Environment.GetEnvironmentVariable("QL_PROBE_PASS_CAPTURED") ?? "0") + ")");

		foreach (var dependent in new[] { false, true })
		{
			var name = dependent ? "ValueDep([SqlQueryDependent] id)" : "Value(id)";

			QlModel<IDataContext> Make(int id)
			{
				var b = new QlModelBuilder<IDataContext>();
				var e = Entity(b);

				if (dependent)
					e.Column("Scale", n => (int?)n.ValueDep(id)!.IntValue).Column("Author", n => n.ValueDep(6)!.TextValue);
				else
					e.Column("Scale", n => (int?)n.Value(id)!.IntValue).Column("Author", n => n.Value(6)!.TextValue);

				return b.Build();
			}

			var m5 = Make(5);
			var m6 = Make(6);

			Program.Run(db, $"QL {name}, model id=5", () => m5.QueryData(db, Text));
			Program.Run(db, $"QL {name}, model id=6", () => m6.QueryData(db, Text));
			Program.Run(db, $"QL {name}, model id=5 again", () => m5.QueryData(db, Text));

			var variable = 5;
			var b2 = new QlModelBuilder<IDataContext>();

			if (dependent)
				Entity(b2).Column("Scale", n => (int?)n.ValueDep(variable)!.IntValue).Column("Author", n => n.ValueDep(6)!.TextValue);
			else
				Entity(b2).Column("Scale", n => (int?)n.Value(variable)!.IntValue).Column("Author", n => n.Value(6)!.TextValue);

			var mv = b2.Build();
			variable = 6;
			Program.Run(db, $"QL {name}, built with variable=5, variable set to 6 after Build", () => mv.QueryData(db, Text));
		}

		Console.WriteLine("===== 2. captured argument, plain linq2db");

		foreach (var dependent in new[] { false, true })
		{
			IQueryable<object?[]> Q(int id)
			{
				if (dependent)
					return db.GetTable<Node>().Where(n => n.NodeTypeID == 12 && n.ValueDep(id)!.IntValue > 2).OrderByDescending(n => n.ValueDep(id)!.IntValue).Select(n => new object?[] { n.NodeID, (int?)n.ValueDep(id)!.IntValue });

				return db.GetTable<Node>().Where(n => n.NodeTypeID == 12 && n.Value(id)!.IntValue > 2).OrderByDescending(n => n.Value(id)!.IntValue).Select(n => new object?[] { n.NodeID, (int?)n.Value(id)!.IntValue });
			}

			var name = dependent ? "ValueDep" : "Value";

			Program.Run(db, $"LINQ {name}(id), id=5", () => Q(5));
			Program.Run(db, $"LINQ {name}(id), id=6", () => Q(6));
			Program.Run(db, $"LINQ {name}(id), id=5 again", () => Q(5));
		}
	}
}
