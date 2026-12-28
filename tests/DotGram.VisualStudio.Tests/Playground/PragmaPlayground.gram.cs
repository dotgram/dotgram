using System;

using DotGram;

namespace DotGram.VisualStudio.Tests.Playground;

// Host for PragmaPlayground.gram.
[Gram("PragmaPlayground.gram")]
public static partial class PragmaPlayground;

// The same lines in a grammar written in the attribute: they are read inside the string, and the
// C# file is shown nothing they cover. Nothing reaches Unused (GRAM4018) or Spare.
[Gram("""
	Start = ['a'..'z']+
	parse Start as EmbeddedPragmaReading

	#pragma warning disable GRAM4018 // kept to show what a pair covers
	Unused = 'u'
	#pragma warning restore GRAM4018

	#pragma warning disable once GRAM4018 // a spare rule, on purpose
	Spare = 's'
	""")]
public static partial class EmbeddedPragmaPlayground;
