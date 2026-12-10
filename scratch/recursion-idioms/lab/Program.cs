namespace Lab;

static class Program
{
	static int Main(string[] args)
	{
		return args[0] switch
		{
			"recursion" => Recursion.Run(args[1..]),
			"normdump"  => NormDump.Run(args[1..]),
			_ => 2,
		};
	}
}
