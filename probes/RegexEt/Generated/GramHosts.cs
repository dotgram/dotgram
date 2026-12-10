using System;

using DotGram;

namespace RegexEt;

// Written by `emit-gram`: one class a pattern that .Gram can say.

[Gram("Generated/Email.gram")]
public static partial class GramEmail;

[Gram("Generated/Url.gram")]
public static partial class GramUrl;

[Gram("Generated/Date.gram")]
public static partial class GramDate;

[Gram("Generated/LogLine.gram")]
public static partial class GramLogLine;

[Gram("Generated/Csv.gram")]
public static partial class GramCsv;

[Gram("Generated/Nested.gram")]
public static partial class GramNested;

public static partial class BenchGram
{
	static partial void Register(System.Collections.Generic.Dictionary<string, (Func<string, int> CountAll, Func<string, int> First)> parsers)
	{
		parsers["Email"] = (t => { var n = 0; foreach (var _ in GramEmail.FindP(t)) n++; return n; }, t => { foreach (var m in GramEmail.FindP(t)) return (int)m.Position; return -1; });
		parsers["Url"] = (t => { var n = 0; foreach (var _ in GramUrl.FindP(t)) n++; return n; }, t => { foreach (var m in GramUrl.FindP(t)) return (int)m.Position; return -1; });
		parsers["Date"] = (t => { var n = 0; foreach (var _ in GramDate.FindP(t)) n++; return n; }, t => { foreach (var m in GramDate.FindP(t)) return (int)m.Position; return -1; });
		parsers["LogLine"] = (t => { var n = 0; foreach (var _ in GramLogLine.FindP(t)) n++; return n; }, t => { foreach (var m in GramLogLine.FindP(t)) return (int)m.Position; return -1; });
		parsers["Csv"] = (t => { var n = 0; foreach (var _ in GramCsv.FindP(t)) n++; return n; }, t => { foreach (var m in GramCsv.FindP(t)) return (int)m.Position; return -1; });
		parsers["Nested"] = (t => { var n = 0; foreach (var _ in GramNested.FindP(t)) n++; return n; }, t => { foreach (var m in GramNested.FindP(t)) return (int)m.Position; return -1; });
	}
}

public static partial class GramSets
{
}
