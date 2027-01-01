# The GitHub Flavored Markdown specification, as GitHub publishes it

`spec.txt` is the GitHub Flavored Markdown Spec, version 0.29-gfm (2019-04-06), published by GitHub
and based on the CommonMark Spec by John MacFarlane, copied byte for byte from
<https://github.com/github/cmark-gfm>, file `test/spec.txt` at tag `0.29.0.gfm.14`, commit
`7fe8904ee31fa24b772ae565c4908b1394850de6`: 216,680 bytes, SHA-256
`7d8e5814befec287ac116786d81ff14e0adc9b13295b4494649e995408fd871c`. The YAML header at its top is
the file's own and carries its licence.

Copyright (C) 2014-15 John MacFarlane (as stated in the cmark-gfm repository's COPYING), with
additions by the cmark-gfm contributors. Licensed under the Creative Commons Attribution-ShareAlike
4.0 International licence (CC BY-SA 4.0): <https://creativecommons.org/licenses/by-sa/4.0/>.
Provided as is, without warranties (see sections 5 and 6 of the licence).

The file is included unmodified, as test data only. It is not covered by this repository's
licence, it is not packed into any package, and its inclusion implies no endorsement by GitHub.
Its examples are read out of it when the tests run; no copy of them is kept beside it.

Only the examples of its extensions are an oracle here (`tests/DotGram.Markdown.Tests`), the
ones whose fence names the extension: GFM is based on an older CommonMark than the one the
parser follows, so its other examples are read from `../CommonMark/spec.txt`. A test holds the
file to the SHA-256 above, so a normalized line ending or an edit fails at once rather than
changing what the examples say.
