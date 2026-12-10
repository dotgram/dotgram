namespace MemoModel;

static partial class C0Gate
{
	/// <summary>The families of the gate: found by the hunt and made least, or written for the door they stand at.</summary>
	static readonly Family[] Families =
	[
		// What is kept of a rule entered at a place: its ends.
		new("ends-complete",    "ends",    "a list is called complete only when the reading that makes it is exhausted",             "eager",           "R0 = ?!(R2 & R1); R1 = R2; R2 = 'a' | 'ab'", ["aaba", "aabab", "ab"]),
		new("ends-growth",      "ends",    "a call that is making the list is served what another reading of the same entry added", "nogrowth",        "R0 = R2? | 'a'; R1 = [^a] & (R2? & R0); R2 = R1", ["bbab", "bab", "bbbab"]),
		new("ends-look",        "ends",    "what is read inside a look is a class of its own",                                       "nolook",          "R0 = R1; R1 = (?!R2) & 'a'; R2 = 'b' & R0", ["b", "ba", "bba"]),
		new("ends-look-pair",   "ends",    "the same, a rule asked inside a look and then outside it",                               "nolook",          "R0 = 'a' & (?=R0)", ["a", "aa"]),
		new("ends-count",       "counts",  "the count of a rule that comes back to itself where it stands is in the key",            "nokappa",         "R0 = (@Still & R0 & 'a')?", ["a", "aa", "aaa"]),
		new("ends-standing",    "counts",  "the standing flag of a rule cut at once is in the key",                                  "nokappa",         "R0 = R1 | R2; R1 = R2 & 'a'; R2 = @Still & R2 | 'aa'", ["aa", "aaa"]),
		new("ends-given-up",    "ends",    "a rule whose reading a look or a group gave up is not called complete",                  "abandoncomplete", "R0 = R2; R1 = ?!'a' | 'b'; R2 = { R1 & 'b' & R1 } & 'a'", ["b", "bb", "bba"]),

		// What is kept of a place inside a rule: its marks.
		new("marks-relative",   "marks",   "a mark that says 'every reading from here ends at an answer already listed' is the cell's own", "globalmarks", "R0 = R1{2,}; R1 = 'b'+", ["bb", "bbb", "bbbb"]),
		new("marks-count",      "counts",  "the turns of the repetitions around a place, as far as they are counted, are in a mark's key",  "nocountclass", "R0 = R1{2,}; R1 = 'a'+", ["aa", "aaa"]),
		new("marks-count-find", "counts",  "the same, across the starts of a search",                                                "nocountclass",    "R0 = 'a'{0,2} & 'b'", ["aaab", "aaaab"]),
		new("marks-through",    "marks",   "a reading cut by a cell's own mark counts as a reading that came through",               "notaint",         "R0 = (([ab] & R1) & 'b'?)*; R1 = (R0 & 'a')?", ["abb", "abbb", "ababb"]),
		new("marks-count-start", "counts", "a mark at the entry's own start holds the entry's count state",                          "nokappaplace",    "R0 = @Still & R1; R1 = ((@Still & R1)* | 'a') & (('a' | @Still & R0) & 'b')", ["aabb", "aabbb"]),
		new("marks-turn",       "marks",   "whether a turn began at the place is in a mark's key (a repetition whose turn may read nothing; the generator refuses such a repetition, GRAM4001)", "noturnbit", "R0 = R1 | 'b'; R1 = [^a] | (R0?){0,2}", ["bba"]),
		new("marks-given-up",   "marks",   "a place whose reading a look, a group or a turn that stood still gave up is not marked read", "abandonmarks", "R0 = ?!('a'+)", ["aa", "aaa", "baa"]),

		// A served call read again for its derivation: the marks of one search.
		new("reread-search",    "reread",  "the marks of a reading-again are one search's: another call of the rule, to another end, has its own", "wantedshared", "R0 = R1 & 'b' | R1 & (R1 & 'a' | R1); R1 = 'a'+", ["aa", "aaa", "aaaa"]),
		new("reread-two",       "reread",  "the same, the two calls in a row",                                                       "wantedshared",    "Start = X & X & 'c' | X & X & 'b'; X = 'a'+", ["aaab", "aaaab"]),
		new("reread-count",     "reread",  "the turns of a counted repetition are in the key of a reading-again's mark",             "wantedcoarse",    "R0 = R1 | R1 & 'a'; R1 = 'a'+ & 'a'{2,} & 'b'", ["aaaba", "aaaaba"]),
		new("reread-count-two", "reread",  "the same, a counted choice that reads a run two ways",                                   "wantedcoarse",    "Start = X & 'c' | X & 'aab'; X = ('aa' | 'a'){2,}", ["aaaab", "aaaaaab"]),

		// Exactness rows: no ingredient is left out, the design has to answer as the plain machine and the generator's parsers do.
		new("served-derivation", "reread", "the derivation of an accepted input that holds a served call",                           "",                "Start = Xs & 'c' | Xs & M & eof; Xs = ('a' | 'aa')+; M = 'a' & M & 'b' | 'ab'", ["aaaabb", "aaab", "aaaaaabbb"]),
		new("standing-turn",    "rule",    "a turn that stands still past the fewest ends the repetition, its other readings not asked", "",            "R0 = (@Still | 'a')* & 'b'", ["ab", "b", "aab"]),
		new("standing-turn-fewest", "rule", "the same below the fewest: the turn is counted",                                        "",                "R0 = (@Still | 'a')+ & 'b'", ["ab", "b", "aab"]),
		new("option-empty",     "rule",    "an option's turn is a turn whatever it read",                                            "",                "R0 = ([a]{0,2} | 'b' & [ab] & [a])? & 'c'", ["c", "ac", "baac"]),
		new("cut-at-once",      "rule",    "a rule with nothing left to read after its call back is cut at once where it stands",    "",                "R0 = 'aa' | @Still & R0 | ('a' | 'b') & 'c'", ["ac", "aa", "bc", "a"]),
		new("c2-look-let",      "C2",      "a look between a nested construct and the loop around it: accepted only by the reading a cut of the outer loop would remove", "", "Start = E & ';'; E = P & ('+' & P)*; P = 'n' | 'l' & E & ?='+'", ["ln+n;", "ln+n+n;", "n+ln+n;", "ln+ln+n;"]),
		new("c2-look-else",     "C2",      "the dangling else with a look",                                                          "",                "Start = S & ';'; S = 'i' & S & ?='e' & ('e' & S)? | 'x'", ["iixex;", "ixex;", "iixexex;"]),
		new("c2-let",           "C2",      "a construct running to the right in a loop of the same rule, refused and accepted",     "",                "Start = E & ';'; E = P & ('+' & P)*; P = 'n' | 'l' & E", ["n+ln+ln!", "n+ln+ln;", "ln+n;"]),
		new("c2-right",         "C2",      "the loop's element is the rule itself",                                                  "",                "Start = E & ';'; E = 'n' & ('+' & E)*", ["n+n+n!", "n+n+n;"]),
		new("c2-dangling",      "C2",      "the dangling else",                                                                      "",                "Start = S & ';'; S = 'i' & S & ('e' & S)? | 'x'", ["iiiixexex!", "iiiixexex;", "iixex;"]),

		// The mark of input that ran out. Nothing marks it inside a negative look (the engine does not write it there,
		// the reader's look puts it back), so what is read inside one is a class of its own.
		new("ranout-negative",         "ran-out", "nothing marks that the input ran out inside a negative look (a literal of several characters, the input cut short)",   "markinnegative", "R0 = ?!R1 & 'b'; R1 = 'acb'", ["ac", "a", "acb"], "outcome"),
		new("ranout-negative-arena",   "ran-out", "the same, the look at a rule that calls itself: a look the engine keeps on its stack",                              "markinnegative", "R0 = ?!R1 & 'b'; R1 = 'acb' | 'c' & R1 & 'c'", ["ac", "cac", "c"], "outcome"),
		new("ranout-negative-counted", "ran-out", "the same, the look at a counted rule",                                                                               "markinnegative", "R0 = ?!R1 & 'b'; R1 = (@Still & R1 & 'c')? & 'acb'", ["ac", "a", "acbc"], "outcome"),
		new("ranout-class",            "ran-out", "what is read inside a negative look is a class of its own: read there and then inside a positive look",             "nonegclass",     "R0 = (?!R1 | ?=R1) & 'b'; R1 = 'acb'", ["ac", "a", "acb"], "outcome"),
		new("ranout-class-arena",      "ran-out", "the same, a rule that calls itself",                                                                                 "nonegclass",     "R0 = (?!R1 | ?=R1) & 'b'; R1 = 'acb' | 'c' & R1 & 'c'", ["ac", "cac", "ca"], "outcome"),
		new("ranout-class-counted",    "ran-out", "the same, a counted rule",                                                                                           "nonegclass",     "R0 = (?!R1 | ?=R1) & 'b'; R1 = (@Still & R1 & 'c')? & 'acb'", ["ac", "a", "acbc"], "outcome"),
		new("ranout-three",            "ran-out", "a counted rule read under ?!, then under ?=, then outside",                                                         "nolook",         "R0 = ?!R1 & 'b' | ?=R1 & 'b' | R1 & 'b'; R1 = (@Still & R1 & 'c')? & 'acb'", ["ac", "a", "acbb"], "outcome"),
		new("ranout-nested",           "ran-out", "a look inside a negative look is inside it",                                                                         "nonegclass",     "R0 = (?!(?=R1) | ?=R1) & 'b'; R1 = 'acb'", ["ac", "a"], "outcome"),

		// Strengths: the strength a rule is read at is in its cell's key.
		new("strength-cell",           "strength", "the strength a rule is read at is in the key: an operand read tightly, then the rule read at 0 from the same place", "nostrength",       "S = E & ';' | P & '!'; P = '-' & E; E = E & '+' & E & <<1 | '-' & E & >>4 | 'n'", ["-n+n!", "-n!", "-n+n;"], "inline"),
		new("strength-cell-two",       "strength", "the same, two calls in a row of a rule with a prefix and a postfix",                                                  "nostrength",       "R0 = R2; R1 = 'b' | R1 & 'a' & >>1 | 'b' & R1 & >>3; R2 = R1 & R1", ["bbab", "bbb", "bab"], "inline"),
		new("strength-level",          "strength", "an operand read one level tighter is not one read at the level",                                                      "strengthoffbyone", "R0 = { R2 } & 'aa'; R2 = R2 & 'a' & R2 & <<0 | 'a'", ["aaaaa", "aaa", "aaaaaaa"], "inline"),

		new("strength-which",          "strength", "which strength a rule is read at is in the key, not only whether it is 0",                                           "strengthcoarse",   "R0 = R3 & R3; R3 = 'b' & 'ba' & R3 & <<3 | R3 & 'a' & <<3 | 'ba' & R3 & >>1 | 'b'", ["bbaba", "bbab", "bbabab"], "inline"),
		new("ceiling-still", "ceiling", "the strength the last operand was read at is in a mark's key: a step that stands still ends the loop under a high ceiling and is refused under a low one, which reads on", "noceiling", "R = 'ab' | 'b' | 'a' & R & >>2 | R & @Still & <<2 | R & 'x' & R & <<1", ["abxb", "abxbxb", "ab"], "inline"),
		new("ceiling-which", "ceiling", "which strength, not only whether there is one: two prefixes of two strengths", "ceilingcoarse", "R = 'b' | 'a' & R & >>3 | 'a' & R & >>2 | R & @Still & <<2 | R & 'x' & R & <<1", ["abxb", "abxbxb", "ab"], "inline"),
		new("ends-growth-return", "ends", "a maker that returns is served what a reading given up inside a group added before it appends its own", "nogrowthreturn", "S = R & ({R & 'a'} & 'z' | 'a'); R = 'q'? | 'b' | 'ba'", ["ba", "bz", "baa"]),
		new("marks-through-start", "marks", "a reading cut by a cell's own mark at the entry's own start counts as one that came through", "taintnotstart", "S = 'a' & R & 'z' | R; R = ('q'? | 'a'? & 'c'?) & 'b'", ["ab", "abz", "acb"]),
		new("marks-turn-outer", "marks", "whether a turn began at the place, of every repetition around it and not the innermost alone (a turn below its fewest may stand still)", "turnbitinner", "R0 = (X & (N & @Ws)+){0,2}; X = 'a' | 'ab' | 'b' | @Still | 'c'; N = @Ws", ["abc", "ab", "abb"]),
		new("reread-turn", "reread", "whether a turn began at the place is in the key of a reading-again's mark", "wantednoturn", "S = R0 & 'z' | R0; R0 = (X & (N & @Ws)+){0,2}; X = 'a' | 'ab' | 'b' | 'abc' | @Still | 'c'; N = @Ws", ["abc", "ab", "abz"]),

		// A served call under a capture, under what builds a value, under a guard: the value is the reading's that ends where it was served.
		new("served-capture",          "served",  "a served call under a capture and a construction: the value built from it",                                          "rereadfirst",      "Start = Xs & 'c' | Xs & M & eof; Xs = ('a' | 'aa')+; M = 'a' & M & 'b' | 'ab'", ["aaab", "aaaabb", "aac"]),
		new("served-turns",            "served",  "served calls in the turns of a repetition: the sequence of their values",                                           "rereadfirst",      "Start = (X & 'c')+ & 'd' | (X & 'ac')+ & 'e'; X = ('a' | 'aa')+", ["aaace", "aacaaace", "aacd"]),
		new("served-guard",            "served",  "a guard asked of a served call's value",                                                                             "rereadfirst",      "R0 = R1 & 'c' | R1~2 & R1 & 'b'; R1 = ('a' | 'aa')+", ["aab", "aaab", "aaaab"]),

		// Door #9: a choice that reads a recursion in both alternatives.
		new("g9",                      "#9",      "a choice that reads a recursion in both alternatives, refused and accepted",                                         "",                 "Start = C & ';'; C = 'b'? & A | A; A = 'a' | 'h' & C", ["hhhhax", "hhhha;", "hbha;"]),
		new("g9-tails",                "#9",      "the same with tails that differ",                                                                                    "",                 "Start = C & eof; C = A & 'x' | A & 'y'; A = 'a' | '(' & C & ')'", ["((ay)y)y!", "((ay)y)y", "(ax)y"]),

		// Regular islands: a part with no call in it that reads a run several ways.
		new("island-pure",             "island",  "a repetition that reads a run two ways, nothing in it observed",                                                    "",                 "Start = ('a' | 'aa')+ & 'b'", ["aaaac", "aaaab", "aab"]),
		new("island-run",              "island",  "a run cut every way",                                                                                                "",                 "Start = ('a'+)* & 'b'", ["aaaac", "aaab", "b"]),
		new("island-rule",             "island",  "the island is a rule's whole body: a cell over an island",                                                           "",                 "Start = Xs & 'b' | Xs & 'c'; Xs = ('a' | 'aa')+", ["aaaad", "aaac", "aab"]),
		new("island-observed",         "island",  "the island's reading is observed: a guard reads which alternatives it took",                                         "",                 "Start = Xs~2 & 'b' | Xs & 'c'; Xs = ('a' | 'aa')+", ["aaab", "aaac", "aab"]),

		// Ingredients that are there and wrong in one scope only: found by the hunt for a variant no family told, and made least.
		new("ends-given-up-turn",      "ends",    "a rule whose reading a turn that stood still gave up is not called complete",                                        "abandoncomplete-turn", "R0 = @Ws | R1; R1 = R0{2,} | 'a'", ["aa", "a", "aaa"]),
		new("marks-given-up-group",    "marks",   "a place whose reading a group gave up is not marked read",                                                           "abandonmarks-group",   "R0 = R1 | 'a'; R1 = { @Still & R0 }", ["ab", "a", "b"]),
		new("marks-count-inner",       "counts",  "the turns of every repetition around a place are in a mark's key, not the innermost's alone",                        "countclassinner",      "R0 = ('a'* & 'a' & ('a'? & 'b'?)+){2,}", ["aa", "aab", "a"]),
		new("ends-growth-end",         "ends",    "a call that has read everything is served what another reading of the same entry added",                             "nogrowthend",          "R0 = 'a'? | (R0 & R0) & ('b' & 'b') | 'b'+", ["b", "bb", "abb"]),
		new("reread-end",              "reread",  "the marks of a reading-again are those of the end it has to reach",                                                  "wantedbyrule",         "R0 = R1 | R1 & (R1 & 'b'); R1 = (?='a') & 'aa'*", ["aab", "aaaab", "ab"]),

		// A counted rule written with its choice in place: the rules the count is kept for are the ones written.
		new("count-inline",            "counts",  "a counted rule with its choice in place: the count is kept for the rule as written",                                "nokappa",          "R0 = (@Still & R0 | 'a')+", ["aa", "a", "aaa"], "inline"),
	];

	/// <summary>The doors of the design, each with the input that grows: what the generator's parsers read in exponential time today.</summary>
	static readonly Door[] DoorList =
	[
		new("g9-refused",   "#9: a choice that reads a recursion in both alternatives, refused",            "Start = C & ';'; C = 'b'? & A | A; A = 'a' | 'h' & C", "rep=|h|ax"),
		new("g9-accepted",  "#9, accepted",                                                                   "Start = C & ';'; C = 'b'? & A | A; A = 'a' | 'h' & C", "rep=|h|a;"),
		new("g9-tails",     "#9 with tails that differ, refused",                                             "Start = C & eof; C = A & 'x' | A & 'y'; A = 'a' | '(' & C & ')'", "nest=(|ay|)y|!"),
		new("g10",          "#10: a repetition that reads a run two ways, inside one rule, refused",          "Start = ('a' | 'aa')+ & 'b'", "rep=|a|c"),
		new("g10x",         "#10 across a rule's end, refused",                                               "Start = Xs & 'b'; Xs = ('a' | 'aa')+", "rep=|a|c"),
		new("g10s",         "#10: a run cut every way, refused",                                              "Start = ('a'+)* & 'b'", "rep=|a|c"),
		new("g10-later",    "#10, accepted only by a later alternative",                                      "Start = ('a' | 'a' & 'a')+ & 'b' | 'a'+ & 'c'", "rep=|a|c"),
		new("rebuild",      "an accepted input whose derivation holds a served call",                         "Start = Xs & 'c' | Xs & M & eof; Xs = ('a' | 'aa')+; M = 'a' & M & 'b' | 'ab'", "nest=aa||b|"),
		new("rebuild2",     "the same with the run across rules",                                             "Start = P & 'c' | P & M & eof; P = X & P?; X = 'a' | 'aa'; M = 'a' & M & 'b' | 'ab'", "nest=aa||b|"),
		new("c2-let",       "C2: a construct running to the right, nested in a loop of the same rule, refused", "Start = E & ';'; E = P & ('+' & P)*; P = 'n' | 'l' & E", "rep=n|+ln|!"),
		new("c2-let-ok",    "C2 let, accepted",                                                               "Start = E & ';'; E = P & ('+' & P)*; P = 'n' | 'l' & E", "rep=n|+ln|;"),
		new("c2-right",     "C2: the loop's element is the rule itself, refused",                             "Start = E & ';'; E = 'n' & ('+' & E)*", "rep=n|+n|!"),
		new("c2-dangling",  "C2: the dangling else, refused",                                                 "Start = S & ';'; S = 'i' & S & ('e' & S)? | 'x'", "nest=ii|x|ex|!"),
		new("c2-dangling-ok", "C2: the dangling else, accepted",                                              "Start = S & ';'; S = 'i' & S & ('e' & S)? | 'x'", "nest=ii|x|ex|;"),
		new("c2-look-let",  "C2 with a look between: accepted only by the reading a cut would remove",        "Start = E & ';'; E = P & ('+' & P)*; P = 'n' | 'l' & E & ?='+'", "rep=ln|+n|;"),
		new("c2-look-else", "C2: the dangling else with a look, accepted",                                    "Start = S & ';'; S = 'i' & S & ?='e' & ('e' & S)? | 'x'", "nest=ii|x|ex|;"),
		new("r1",           "counted (R1): a rule that comes back twice where it stands, refused",            "Start = A & eof; A = (@Still & A)? & @Still & A | 'b' & A", "rep=|b|"),
		new("e8b",          "counted and ambiguous (8b), refused",                                            "Start = E & eof; E = 'a' | @Still & E & '+' & E", "rep=a|+a|!"),
		new("nest-x",       "a counted chain whose operand holds the expression again, refused",              "Start = G & eof; G = @Ws & G & '+' & D | D; D = [0-9]+ | '(' & G & ')'", "nest=(|1|)|x"),
		new("chain-ok",     "the counted chain on a sum, accepted",                                           "Start = G & eof; G = @Ws & G & '+' & D | D; D = [0-9]+ | '(' & G & ')'", "rep=1|+1|"),
		new("chain-bad",    "the counted chain on a sum, refused",                                            "Start = G & eof; G = @Ws & G & '+' & D | D; D = [0-9]+ | '(' & G & ')'", "rep=1|+1|!"),
		new("count2",       "two counted rules in one component",                                             "Start = A & eof; A = @Still & A & 'a' | @Still & B & 'b' | 'x'; B = @Still & B & 'b' | @Still & A & 'a' | 'y'", "rep=x|ab|!", Sizes: "2,4,8,16,32,64"),
		new("count3",       "three counted rules in one component",                                           "Start = A & eof; A = @Still & A & 'a' | @Still & B & 'b' | 'x'; B = @Still & B & 'b' | @Still & C & 'c' | 'y'; C = @Still & C & 'c' | @Still & A & 'a' | 'z'", "rep=x|abc|!", Sizes: "2,4,8,16,32"),
		new("trim",         "find: ' '+ & eof",                                                               "T = ' '+ & eof", "rep=x| |x", Find: true),
		new("num",          "find: digits '-' digits 'x'",                                                    "T = [0-9]+ & '-' & [0-9]+ & 'x'", "rep=|12-|", Find: true),
		new("num-run",      "find: the same over two long runs",                                              "T = [0-9]+ & '-' & [0-9]+ & 'x'", "nest=1|-|2|", Find: true),
		new("word-rules",   "find: W ' ' W 'x' with the runs in a rule",                                      "T = W & ' ' & W & 'x'; W = [ab]+", "rep=|ab |", Find: true),
	];
}
