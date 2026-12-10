using System.Diagnostics;
using System.Globalization;
using System.Text;

using LayoutProbe;

var command = args.Length > 0 ? args[0] : "help";
var here    = AppContext.BaseDirectory;

try
{
	switch (command)
	{
		case "toy":
			return ToyRun.Run(here);

		case "docs":
			return MdRun.Docs(here, args[1], args[2]);

		case "python":
			return PyRun.Docs(here, args[1], args[2], args[3..]);

		case "pytrivia":
			return PyRun.Docs(here, args[1], args[2], args[3..], trivia: true);

		case "triv":
			return Triv.Run(here);

		case "nest":
			return Nest.Run();

		case "ladder":
			return Ladders.Run(here, args[1..]);

		case "one":
			return Ladders.One(here, args[1..]);

		case "check":
		{
			// Compiles a grammar file as it stands and says what the generator told of it.
			var compiled = Compiled.Of(File.ReadAllText(args[1]), "Checked", "", new Reading(true, DotGram.Grammar.CarrierKind.Immediate));

			foreach (var told in compiled.Told)
				Console.WriteLine(told);

			Console.WriteLine("compiles");

			return 0;
		}

		default:
			Console.Error.WriteLine("usage: LayoutProbe toy | triv | nest | docs <in> <out> | python <in> <out> [readings] | pytrivia <in> <out> [readings] | ladder [family or case] | one <case> <methods|engine> <sizes> | check <grammar>");

			return 2;
	}
}
catch (InvalidOperationException refused)
{
	Console.Error.WriteLine(refused.Message);

	return 3;
}
