; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.4.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
GRAM0013 | DotGram | Warning | DotGramReportGeneration has a value it does not take

## Release 0.3.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
GRAM0010 | DotGram | Error | The generated parser needs C# 8 or later
GRAM0011 | DotGram | Error | The location type declares no Locate
GRAM0012 | DotGram | Error | A name was renamed in 0.3.0
GRAM0017 | DotGram | Info | A local grammar file is not the grammar a referenced assembly carries
GRAM4059 | DotGram | Warning | A grammar publishes nothing, and nothing includes it

## Release 0.2.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
GRAM0009 | DotGram | Error | A buffer or limit option is out of range

## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
GRAM0001 | DotGram | Error | The .Gram generator encountered an internal error
GRAM0002 | DotGram | Error | A class hosting a grammar must be partial
GRAM0003 | DotGram | Error | No grammar file for a [Gram] class
GRAM0004 | DotGram | Error | More than one grammar file matches
GRAM0005 | DotGram | Error | The name a grammar is included under is not an identifier
GRAM0006 | DotGram | Error | Two readings of one grammar want the same scope
GRAM0007 | DotGram | Error | The name a grammar is compiled under is not an identifier
GRAM0008 | DotGram | Error | Two grammars are included under one name
