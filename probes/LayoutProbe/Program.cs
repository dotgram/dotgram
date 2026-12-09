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

		case "ladder":
			return Ladders.Run(here, args[1..]);

		case "one":
			return Ladders.One(here, args[1..]);

		default:
			Console.Error.WriteLine("usage: LayoutProbe toy");

			return 2;
	}
}
catch (InvalidOperationException refused)
{
	Console.Error.WriteLine(refused.Message);

	return 3;
}
