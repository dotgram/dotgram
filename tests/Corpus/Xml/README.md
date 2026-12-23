# Documents the XML example reads

Sixty small XML documents (122 bytes to 4.7 KB) that `examples/DotGram.Examples/Formats/XmlExample.cs`
accepts. The example reads a cut-down dialect: elements, attributes in either quote, text, and no prolog,
comments, namespaces or entities, so the XML files found elsewhere in the repository (project files, props)
are all refused by it and cannot serve as an accepted corpus.

Provenance: generated for this repository, not copied from anywhere. A seeded pseudo-random walk (seed
20261223) over a small vocabulary of element, attribute and word names built each tree, to a depth of one to
seven levels, alternately written on one line and indented, with self-closing and spaced tags and both quote
styles; documents under 120 bytes or over 5,000 bytes were redrawn. `tests/DotGram.Tests.Slow/XmlCorpusTests.cs`
holds every file here to being accepted.
