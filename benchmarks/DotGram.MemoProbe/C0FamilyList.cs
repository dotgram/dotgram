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
