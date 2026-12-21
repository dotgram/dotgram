# The CommonMark specification, as its author publishes it

`spec.txt` is the **CommonMark Spec**, version 0.31.2 (2024-01-28), by John MacFarlane, copied
byte for byte from <https://github.com/commonmark/commonmark-spec>, tag `0.31.2`, commit
`9103e341a973013013bb1a80e13567007c5cef6f`: 205,025 bytes, SHA-256
`257c41ad946f7a1414a499aca402a1aa8fdac3678532266611348c1cf54f4b80`. The YAML header at its
top is the file's own and carries its licence.

Copyright (C) 2014-16 John MacFarlane. Licensed under the Creative Commons
Attribution-ShareAlike 4.0 International licence (CC BY-SA 4.0):
<https://creativecommons.org/licenses/by-sa/4.0/>.

The file is included unmodified, as test data only. It is not covered by this repository's
licence, and it is not packed into any package.

The 652 examples are read out of it when the tests run (`tests/DotGram.Markdown.Tests`); no
copy of them, in any form, is kept beside it. A test holds the file to the SHA-256 above, so a
normalized line ending or an edit fails at once rather than changing what the examples say.
Any other file that has to quote an example's text lives in this directory, is named here, and
is under the same licence.
