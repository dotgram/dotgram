# The HTML named character references, as WHATWG publishes them

`entities.json` is the table of named character references of the HTML Living Standard,
<https://html.spec.whatwg.org/entities.json>, fetched 2026-12-21 (served with Last-Modified
Wed, 12 Nov 2025 00:20:03 GMT), copied byte for byte: 145,897 bytes, SHA-256
`d741d877ac77c4194c4ad526b5b4a19aef8dfe411ab840a466891cdbb9f362e6`. The standard is a living
one and the file has no version of its own: the SHA-256 is its pin.

Copyright (c) WHATWG (Apple, Google, Mozilla, Microsoft). Licensed under the Creative Commons
Attribution 4.0 International licence (CC BY 4.0): <https://creativecommons.org/licenses/by/4.0/>.
To the extent portions of it are incorporated into source code, as in the generated table, they
are licensed under the BSD 3-Clause License instead (full text in the header of
`src/DotGram.Markdown/Entities.Table.cs`).

The file is included unmodified, as test data and as the source of a generated table. It is
not covered by this repository's licence, and it is not packed into any package.

The table of names the Markdown parser in `src/DotGram.Markdown` resolves is derived from it —
the 2,125 names that end in `;`, converted to C# source — and says so in its header. A test
holds this file to the SHA-256 above and the table to this file.
