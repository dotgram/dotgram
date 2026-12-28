0.5.0 (unreleased)

FIXED

- A generated parser's refusal at a character no token begins with (Lexical = true) writes the quote, the backslash, a tab, CR and LF as C#'s escapes (`'\''`, `'\\'`, `'\t'`, `'\r'`, `'\n'`), where it wrote their codes (`'\u0027'`, `'\u005C'`, `'\u0009'`, `'\u000D'`, `'\u000A'`). A space other than U+0020, a format character, a line or paragraph separator and a lone surrogate are written by their codes, where they were written as themselves, and a surrogate pair is written whole, where its first half was; a character above U+FFFF is so written as itself whatever it is. The .gram compiler's GRAM1005 writes a control, and each of the characters named above, the same way, where it wrote them as themselves. A generated parser takes this once it is generated again.
- A .dotgram.json in the output folder that lists a file with "name": null is refused as a manifest the tool did not write, with the message that says to delete it, as one with a name that is not a string already was; the tool crashed with NullReferenceException.

0.4.1

FASTER (each takes effect once the parser is generated again)

- dotnet dotgram generate and the native executable generate what DotGram 0.4.1 generates: in a grammar cut in two (Lexical = true), a token whose rest is read by a rule that reaches itself no longer costs time exponential in its nesting where two alternatives read the same nested text, each before it could be refused: the second read it again, at every level. The engine that reads such a token remembers, within one reading, every place each call of such a rule ended, and a later call of the rule at the same place is handed those endings and reads nothing; a reading that has taken back many calls begins again, remembering from its start. A call that can end at many places hands each of them on, so a nest of such calls still costs the square of its depth, in time and in memory. A lexer with a guard that reads a value (when @(…) over the name of a rule that builds one) remembers nothing, and is read as it was. The parsers of other grammars are generated as before.

0.4.0

Since 0.3.0. A native executable of the tool, for a .gram, beside the .NET tool.

NEW

- The native executable: dotgram (dotgram.exe on Windows), one file per platform (linux-x64, linux-arm64, win-x64, win-arm64, osx-x64, osx-arm64), compiled ahead of time and attached, as an archive per platform, to the GitHub release of the version. It needs no .NET and no SDK (on Linux, the system's ICU library, as .NET itself does), and generates a .gram as the .NET tool does: the same options, output, messages and exit codes, in a fraction of the time (a small grammar in about 0.2 s against 2.4 s, measured on Linux x64 on a busy machine: directions, not benchmarks). It reads a .gram and not a project: a project is answered with exit 3, pointing at the .NET tool, since a project brings its other source generators and an executable compiled ahead of time cannot load them. Its Unicode tables (GRAM0007) are those of .NET 10, which it is built with, where the .NET tool uses the newest runtime installed: generate a grammar whose names use a letter that a later Unicode version added with the .NET tool. The .NET tool (dotnet tool install DotGram.Cli) is as it was. docs/cli.md, "Two distributions".

FIXED

- dotnet dotgram generate shows its progress lines and summary whatever DotGramReportGeneration the project sets, and where the project's value is not one the property takes, reports GRAM0013 itself, at the severity the build gives it; before, it handed the value on, said GRAM0013 and had no summary to show.
- Stopping the tool (Ctrl+C) while it reads a project no longer lets it start the next MSBuild process it had to ask: a stop that came between two of them found nothing to end, and the next one ran on.

0.3.0

New in 0.3.0: dotnet dotgram generate writes the parsers a build would generate, for a project (as its own build gives the compiler its inputs) or for one .gram file, so that the project compiles them and does not reference the DotGram package. For large grammars, whose generation shows in a cold build. The files are byte for byte what DotGram writes in dotnet build of the project, for a restored project built with the same SDK, apart from relative #line paths (--line-paths absolute for the build's), no generation report files, and the line endings of the EmbeddedAttribute definition. Reads a project with .NET SDK 8.0.100 or newer, and generates only where that SDK's compiler can run DotGram (SDK 9.0.300 or newer for this version); a .gram input needs no SDK compiler; runs on .NET 8 and later, on the newest runtime installed. dotnet dotgram --skill prints the guide for coding agents; docs/cli.md in the repository is the reference. The code it writes may be used on terms of your choice: the grant is licenses/LICENSE-GENERATED-CODE, in this package.