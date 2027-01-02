// The table of full case foldings below (Expanding, Expansions) is derived from CaseFolding.txt, Unicode 16.0,
// https://www.unicode.org/Public/16.0.0/ucd/CaseFolding.txt (status F). Changes: converted to C# source.
//
// UNICODE LICENSE V3
//
// COPYRIGHT AND PERMISSION NOTICE
//
// Copyright © 1991-2027 Unicode, Inc.
//
// NOTICE TO USER: Carefully read the following legal agreement. BY
// DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR
// SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE
// TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT
// DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.
//
// Permission is hereby granted, free of charge, to any person obtaining a
// copy of data files and any associated documentation (the "Data Files") or
// software and any associated documentation (the "Software") to deal in the
// Data Files or Software without restriction, including without limitation
// the rights to use, copy, modify, merge, publish, distribute, and/or sell
// copies of the Data Files or Software, and to permit persons to whom the
// Data Files or Software are furnished to do so, provided that either (a)
// this copyright and permission notice appear with all copies of the Data
// Files or Software, or (b) this copyright and permission notice appear in
// associated Documentation.
//
// THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
// KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
// THIRD PARTY RIGHTS.
//
// IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
// BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
// OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
// WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
// ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
// FILES OR SOFTWARE.
//
// Except as contained in this notice, the name of a copyright holder shall
// not be used in advertising or otherwise to promote the sale, use or other
// dealings in these Data Files or Software without prior written
// authorization of the copyright holder.

using System;
using System.Text;

namespace DotGram.Markdown;

/// <summary>
/// The common form of a link label, which two labels that match share: every run of spaces, tabs
/// and line endings one space, none at either end, and the text case folded as Unicode folds it.
/// </summary>
/// <remarks>
/// <para>
/// A label is matched as written, its escapes and references left as they stand; only its case
/// and its whitespace are made common.
/// </para>
/// <para>
/// A character is folded through upper case and back to lower, which is Unicode's simple case
/// folding wherever two characters have one; the characters whose full folding is longer than one
/// character are folded by <see cref="Expanding"/>, whether the label writes them or writes a
/// character that folds to one of them (<c>\u1E9E</c> to <c>\u00DF</c>, and both to <c>ss</c>).
/// </para>
/// </remarks>
static class LinkLabels
{
	/// <summary>
	/// The characters whose full case folding is more than one character: the entries of status F
	/// in Unicode's <c>CaseFolding.txt</c> (Unicode 16.0). Each folds to the string of
	/// <see cref="Expansions"/> at its index.
	/// </summary>
	const string Expanding =
		"\u00DF\u0130\u0149\u01F0\u0390\u03B0\u0587\u1E96" +
		"\u1E97\u1E98\u1E99\u1E9A\u1E9E\u1F50\u1F52\u1F54" +
		"\u1F56\u1F80\u1F81\u1F82\u1F83\u1F84\u1F85\u1F86" +
		"\u1F87\u1F88\u1F89\u1F8A\u1F8B\u1F8C\u1F8D\u1F8E" +
		"\u1F8F\u1F90\u1F91\u1F92\u1F93\u1F94\u1F95\u1F96" +
		"\u1F97\u1F98\u1F99\u1F9A\u1F9B\u1F9C\u1F9D\u1F9E" +
		"\u1F9F\u1FA0\u1FA1\u1FA2\u1FA3\u1FA4\u1FA5\u1FA6" +
		"\u1FA7\u1FA8\u1FA9\u1FAA\u1FAB\u1FAC\u1FAD\u1FAE" +
		"\u1FAF\u1FB2\u1FB3\u1FB4\u1FB6\u1FB7\u1FBC\u1FC2" +
		"\u1FC3\u1FC4\u1FC6\u1FC7\u1FCC\u1FD2\u1FD3\u1FD6" +
		"\u1FD7\u1FE2\u1FE3\u1FE4\u1FE6\u1FE7\u1FF2\u1FF3" +
		"\u1FF4\u1FF6\u1FF7\u1FFC\uFB00\uFB01\uFB02\uFB03" +
		"\uFB04\uFB05\uFB06\uFB13\uFB14\uFB15\uFB16\uFB17";

	static readonly string[] Expansions =
	[
		"ss", "i\u0307", "\u02BCn", "j\u030C", "\u03B9\u0308\u0301", "\u03C5\u0308\u0301",
		"\u0565\u0582", "h\u0331", "t\u0308", "w\u030A", "y\u030A", "a\u02BE", "ss", "\u03C5\u0313",
		"\u03C5\u0313\u0300", "\u03C5\u0313\u0301", "\u03C5\u0313\u0342", "\u1F00\u03B9",
		"\u1F01\u03B9", "\u1F02\u03B9", "\u1F03\u03B9", "\u1F04\u03B9", "\u1F05\u03B9",
		"\u1F06\u03B9", "\u1F07\u03B9", "\u1F00\u03B9", "\u1F01\u03B9", "\u1F02\u03B9",
		"\u1F03\u03B9", "\u1F04\u03B9", "\u1F05\u03B9", "\u1F06\u03B9", "\u1F07\u03B9",
		"\u1F20\u03B9", "\u1F21\u03B9", "\u1F22\u03B9", "\u1F23\u03B9", "\u1F24\u03B9",
		"\u1F25\u03B9", "\u1F26\u03B9", "\u1F27\u03B9", "\u1F20\u03B9", "\u1F21\u03B9",
		"\u1F22\u03B9", "\u1F23\u03B9", "\u1F24\u03B9", "\u1F25\u03B9", "\u1F26\u03B9",
		"\u1F27\u03B9", "\u1F60\u03B9", "\u1F61\u03B9", "\u1F62\u03B9", "\u1F63\u03B9",
		"\u1F64\u03B9", "\u1F65\u03B9", "\u1F66\u03B9", "\u1F67\u03B9", "\u1F60\u03B9",
		"\u1F61\u03B9", "\u1F62\u03B9", "\u1F63\u03B9", "\u1F64\u03B9", "\u1F65\u03B9",
		"\u1F66\u03B9", "\u1F67\u03B9", "\u1F70\u03B9", "\u03B1\u03B9", "\u03AC\u03B9",
		"\u03B1\u0342", "\u03B1\u0342\u03B9", "\u03B1\u03B9", "\u1F74\u03B9", "\u03B7\u03B9",
		"\u03AE\u03B9", "\u03B7\u0342", "\u03B7\u0342\u03B9", "\u03B7\u03B9", "\u03B9\u0308\u0300",
		"\u03B9\u0308\u0301", "\u03B9\u0342", "\u03B9\u0308\u0342", "\u03C5\u0308\u0300",
		"\u03C5\u0308\u0301", "\u03C1\u0313", "\u03C5\u0342", "\u03C5\u0308\u0342", "\u1F7C\u03B9",
		"\u03C9\u03B9", "\u03CE\u03B9", "\u03C9\u0342", "\u03C9\u0342\u03B9", "\u03C9\u03B9", "ff",
		"fi", "fl", "ffi", "ffl", "st", "st", "\u0574\u0576", "\u0574\u0565", "\u0574\u056B",
		"\u057E\u0576", "\u0574\u056D"
	];

	/// <summary>The common form of <paramref name="label"/>, the text between its brackets.</summary>
	public static string Normalized(string label)
	{
		var key   = new StringBuilder(label.Length);
		var space = false;

		for (var index = 0; index < label.Length; index++)
		{
			var character = label[index];

			if (character is ' ' or '\t' or '\n' or '\r')
			{
				space = key.Length > 0;

				continue;
			}

			if (space)
				key.Append(' ');

			space = false;

			// A character outside the Basic Multilingual Plane is folded whole; none of them expands.
			if (char.IsHighSurrogate(character) && index + 1 < label.Length && char.IsLowSurrogate(label[index + 1]))
			{
				key.Append(label.Substring(index, 2).ToUpperInvariant().ToLowerInvariant());
				index++;

				continue;
			}

			var folded = char.ToLowerInvariant(char.ToUpperInvariant(character));
			var at     = folded < Expanding[0] ? -1 : Expanding.IndexOf(folded);

			if (at < 0 && character >= Expanding[0])
				at = Expanding.IndexOf(character);

			if (at < 0)
				key.Append(folded);
			else
				key.Append(Expansions[at]);
		}

		return key.ToString();
	}
}
