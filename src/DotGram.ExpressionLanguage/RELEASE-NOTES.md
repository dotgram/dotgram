0.5.0 (unreleased)

BREAKING CHANGES, and what to write instead

- A refusal quotes at most 80 characters of the input, the last an ellipsis where it is cut, and names at most 100 things that would have fit (the generator's notes): a name nothing declares, a member a type does not have or a list of argument types is cut at 80 characters. A message that named or quoted more changes text.
- ExpressionParser.Outcome.Starved is ExpressionParser.Outcome.Incomplete, the name every generated parser now gives the answer that the text ran out where more was needed. Its value is 2 as before: case ExpressionParser.Outcome.Starved: is case ExpressionParser.Outcome.Incomplete:, and Match<T>.ToString() says Incomplete at 5: ... where it said Starved at 5: ....
- ResolutionScope.ImportsDefault is ResolutionScope.UsesDefaultImports, the pair of WithoutDefaultImports(): scope.ImportsDefault is scope.UsesDefaultImports.
- ExpressionParser.ParserLimits has MaxExtraStacks alone: MaxBufferedInputLength and WithMaxBufferedInputLength are gone. ExpressionParser reads whole strings, which it holds in no buffer, and the limit bounded nothing. Drop the call: ExpressionParser.Limits = ExpressionParser.Limits.WithMaxExtraStacks(n) is as it was.

SECURITY

- A text nested a few thousand levels deep ended the process with a stack overflow, which nothing can catch, on the 1 MiB stack Windows gives a process's main thread and sooner on a smaller one: a chain of ?. (about 2,300 levels), member initializers inside member initializers (2,150), conditionals whose branches meet in no type (4,300), and a deep expression in a text that also has a lambda or a switch waiting for its type (between 5,000 and 20,000). The generated parser already carried such a reading onto stacks of its own; the package's own walks of what it read did not. They do now: they go on on a stack of their own where theirs runs low, and ExpressionParser.Limits.WithMaxExtraStacks(n) is still what bounds the depth the parser lets through. 0.4.0 and earlier are affected.
- A lambda returning a type nested a few thousand levels deep — (x, (x, …)), new List<List<…>>(), even a flat tuple of 20,000 elements, which nests seven to a level — ended the process the same way inside the runtime, which binds the lambda's delegate, and compiles it, by recursing over the type's nesting. ExpressionParser makes its lambdas on a stack with room for their types now. A text that builds a type a few hundred levels deep and is then refused by an operator or a conversion still ends the process, because the runtime names the type in its refusal by the same kind of recursion, and so does an array of a value tuple nested about ten thousand deep: docs/untrusted-input.md says how deep, and what to do meanwhile. Compiling such a lambda (ExpressionParser.Compile among the ways), naming its type, and running a compiled lambda that builds a deep tuple are the runtime's recursion still, on the caller's stack: see docs/untrusted-input.md.

- New ExpressionParser.ParserLimits.MaxDepth and WithMaxDepth(int): ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(128) bounds how deep a text may nest - a parenthesis, a call inside a call's arguments, a tuple inside a tuple, a generic argument, the right operand of an operator are each a level - and how deep a type the text makes may nest, those it makes in a loop or from a list included: a rank of int[][]...[], a step of a chain such as .Select(x => new[] { x }), what an operator gives back, and the elements of a tuple or an array, a flat tuple's type nesting a level for every seven elements. A hole of an interpolated string and the body of a lambda read again once its parameters have types are read by readings of their own; each is a level, refused past 128 inside one another, and the one k deep is read with 128 - k + 1 levels, so a text nests at most 128 x 131 / 2 levels in all, and 128 where it has no such reading. Past the limit, Parse, TryParse and Compile throw InsufficientExecutionStackException before the type is made, so the texts above that still ended the process - default(int[] x 400) + 1, a tuple 300 deep or a flat tuple of 2,100 elements compared with itself, an array of a tuple ten thousand deep, a deep tuple compiled or run - are refused while they are read; at 128, every one of them the tests know is read and compiled on a thread of 256 KiB and run there, except a flat tuple of 896 elements, which runs on 1 MiB; at 64 every one of these shapes runs on 256 KiB. The limit bounds how deep the text nests, not how deep a tree its value is, nor how large a value is: a run of a left-recursive operator, x + x + ... + x, is a loop and no level, and builds a tree as deep as it is long, which Expression.ToString(), the runtime's own Compile (LambdaExpression.Compile and ExpressionParser.Compile end the process on a run of about 1,800 && or || operands on 256 KiB, 8,000 on 1 MiB, with or without a limit) or a recursive walk of the caller's can overflow on; .Select(a => (a, a)) fifteen times makes a value whose run ends the process on 256 KiB; and refusing nested holes costs about MaxDepth re-reads of the text (20 to 25 seconds for a megabyte at 128). Bound the text's length for all of these (docs/untrusted-input.md). A refusal names the limit that was set, in whichever reading it is raised. A text nested 262,144 calls deep, which took 333 billion instructions to read, is refused in 0.34 billion. No limit is set by default: until one is, the language reads as it did, at the same cost (0.2 % more instructions on a set of everyday texts). docs/untrusted-input.md says which limit to set.

FASTER

- Blocks, loops and try blocks one inside another are read in time that grows with their number. Each block was put among the blocks read so far by moving every block inside it, and what it declares was looked for among everything declared inside it, so the time grew with the square of the depth: 65,536 blocks one inside another, each declaring a variable (1.3 MB of text), took 27 s and take 0.2 s, and as many try blocks with a handler each (2.5 MB) took 25 s and take 0.2 s. Lambdas that say no types, nested in one another, wrote the same blocks down again at every reading, and a nest too deep for the limit on lambdas read again is refused in time that grows with the text: 4,000 of them (105 KB) took 14 s to refuse and take 2.4 s, with braces around each body 37 s and 1.6 s. What is left is the reading the limit allows.
- A conditional in the first branch of another, b ? b ? b ? 1 : 2 : 2 : 2, an if in an if, and a chain of ?. that ends in a call giving nothing are built in time that grows with the nesting, where building each level asked its type across every level inside it: 16,384 levels of ?: (128 KB) took 1.3 s and take 20 ms, 65,536 levels took 20 s and take 50 ms, and 65,536 levels of an if with a block (0.7 MB) took 15 s and take 60 ms.
- A name that is neither declared nor a type costs the same however many such names the process has been asked, where each of them counted all the ones remembered: 1,000 lambdas nested in one another, each naming its parameter differently, with a mistake after them (25 KB) took 0.5 s to refuse and take 0.2 s.

FIXED

- A refusal at a character no token begins with writes the quote, the backslash, a tab, CR and LF as C#'s escapes (`'\''`, `'\\'`, `'\t'`, `'\r'`, `'\n'`), where it wrote their codes (`'\u0027'`, `'\u005C'`, `'\u0009'`, `'\u000D'`, `'\u000A'`). A space other than U+0020, a format character, a line or paragraph separator and a lone surrogate are written by their codes, where they were written as themselves, and a surrogate pair is written whole, where its first half was; a character above U+FFFF is so written as itself whatever it is.
- A lambda that says no types takes them from the variable of a delegate type it is declared with or assigned to, from the array element it is assigned to, and from the element type of the array it is written in: Func<int, int> f = y => y + x; was refused with "Expression of type 'System.Delegate' cannot be used for assignment to type 'System.Func`2[System.Int32,System.Int32]'", and new Func<int, int>[] { y => y + x } with "An expression of type 'System.Delegate' cannot be used to initialize an array of type 'System.Func`2[System.Int32,System.Int32]'". Put in an object, a Delegate or an Expression<...>, it is refused as before.
- A refused text was answered with "nothing named 'x' is declared here." of a word that means something where it is written: the parameter of a lambda that says no types, xs.Select(a => a +), and a type, a namespace, a member a using static gives or the var of a declaration, read as such after it was asked about as a name, Math.Abs(xs.Select(v => v +).Sum()). Neither is told any more; the text is refused where the parse gave up, here with "Expected an expression." after the +. A word that is a name nothing declares is told as before.

CHANGED

- A refusal where the next line of a block was wanted says "Expected a statement or '}'.", where it named the closing brace, and "else", "case" or "default" beside it, as in "Expected '}'.".
- The tree of conditionals nested in the branch taken more than 32 deep - a ?: in the first branch of another, an if in an if, a chain of ?. that ends in a call giving nothing, a block that ends in one of them - holds a node of its own type at every 32nd level, so that no node's type is asked across more than 32 others: a Convert to that type where it gives a value, and where it gives nothing, which has no conversion, a block that ends in an empty expression. It compiles to the same code and answers the same; code that walks the tree meets the node.
- A word with => after it is no longer told as a name nothing declares, since it may be the parameter of a lambda. A switch arm whose pattern ends in such a word and is not that word alone, -limit => 1 or 1 + limit => 1 with no limit declared, is refused where the parse gave up, with "Expected a name." after the arm, where it said "nothing named 'limit' is declared here." at the word; with limit declared it was refused so already. A pattern that is one name, limit => 1, is told as before.

LEFT OUT OF THE 0.4.0 NOTES

0.4.0 made these changes too, and its notes did not say so; none of them is new in 0.5.0. They are said against 0.3.0.

- BREAKING. TryParseX(..., out value) is annotated [MaybeNullWhen(false)] in the netstandard2.0 build as in net10.0: nullable analysis may warn where value is used after a failed parse.
- NEW. Match<T>.ToString(): Success at 0: value, NoMatch at 7: Expected ..., in the invariant culture.
- CHANGED. A text that ends in with after an operand ("a" with, x with ) is Starved, where it was NoMatch: the look for with { ... } asks for the brace through a negative look, and only with itself at the end asks in the open. The place and the messages are as they were (Expected 'with'. at wih { included); nothing else moves.

0.4.1

FASTER

- Interpolated strings nested in each other's holes, with a string in a hole that never closes or closes late, are read in time that grows with their length, where every level of the nest cost what all the levels inside it did, two to nine times over: $"a{$"""a" + $"a{$"""a" + … x}"}" was read once for every way of reading the holes around each raw string left open. A raw string left open inside a raw one still costs the square of the nesting (KNOWN ISSUES, below). Other texts read as fast as they did, within a few per cent.

KNOWN ISSUES

- Interpolated strings nested in one another's holes, $"{$"{$"{x}"}"}", are read in time and memory that grow with the square of the depth: about 2 s and 0.1 GB at 8 KB, 7 s and 0.3 GB at 16 KB, 2 minutes and 3 GB at 64 KB. A raw string left open in a raw string's hole, nested, $"""{$"""{$"""{ …, costs the same before the text is refused: about 1.4 s and 0.1 GB at 8 KB, 5 s and 0.3 GB at 16 KB, 2 minutes and up to 5 GB at 64 KB. Bound the size of untrusted input.
- A chain of comparisons written as generics, a < a < a < … > b, is read in time that grows with the square of its length, because every a is tried as the start of a generic type's arguments first: 4,000 operands (about 16 KB) take about 0.4 s, 8,000 about 1.6 s. Bound the size of untrusted input.

0.4.0

Since 0.3.0. The package runs under trimming and Native AOT, in part, a text with many terms whose construction fails is refused after one exception, not one for every term, and a text whose untyped lambdas would be read again too often is refused.

SECURITY

- Reading a text could take time exponential in its nesting depth, valid and invalid texts alike. An if where a value is wanted, the last expression of a block with no ';' and a declaration whose type is inferred were read once for every way they could be read, and a lambda whose parameters say no types once for every type the calls around it could give them, the readings multiplying with every level. The first are now read once; lambdas read again are held to a limit that grows with the length of the text, past which the text is refused (BREAKING CHANGES, below), and many such lambdas, side by side or nested, no longer cost the square of their number (FASTER, below). Lambdas whose parameters say their types are read once, as before. 0.3.0 and earlier are affected, and there is no 0.3.x release with this fix. The package is still not a sandbox: read text you do not control in a process of its own.

BREAKING CHANGES, and what to do

- A text whose lambdas that say no types would be read again too often is refused, by a limit on lambdas read again that counts both the readings and the text they read - TryParse answers with a failed match, Parse throws FormatException, as for any other refusal, and the message says to write the parameter types: such a lambda is read once for each type a call could give its parameters, and a lambda inside it once for each reading of the one around it, so calls that each give their lambdas two or more types, nested a few levels deep, reach it, and so does a nest of them far deeper than anything written by hand. A lambda in calls that give it one type is read once, and LINQ nested as deep as people write it stays well under the limit. What to do: write the lambdas' parameter types, (int x) => … rather than x => …, which are read once whatever the overloads.
- Parse, TryParse and Compile carry [RequiresUnreferencedCode] and [RequiresDynamicCode] (the package finds what a text names by reflection and builds generic instantiations at run time), so a project that runs the trim or AOT analyzers - PublishTrimmed, PublishAot, IsAotCompatible - is warned IL2026 and IL3050 where it calls them, which fails its build under warnings as errors. What to do: put the same attributes on the calling method, so its own callers are told; or, where the application keeps what its texts name, suppress the warning there with UnconditionalSuppressMessage.
- ExpressionParser.Outcome's values change: NoMatch is 0 and Success 1, where Success was 0 and NoMatch 1 (Starved stays 2), so that a Match nobody made - a default one, a field never set - is no longer a success. The names are unchanged and source compiles as before, but an enum value is compiled into the caller: an assembly built against 0.3.0 that compares an Outcome reads a refusal as a success until it is built again. Rebuild everything that references the package, and do not store an Outcome as its number.

NEW

- ExpressionParser.Limits sets how many extra stacks a parse may take on deep nesting (ParserLimits.MaxExtraStacks; int.MaxValue, the default, is no limit, and zero is none).
- Native AOT and trimming, in part: the package is marked AOT-compatible on net10.0, and under Native AOT a text over what the application kept reads and runs, its tree interpreted. The entry points that take no assembly throw there (pass the assembly or a ResolutionScope), and so does a generic instantiation nothing compiled ahead of time; members the trimmer removed are names the text cannot find. The README's "Native AOT and trimming" has the list.

FASTER

- A text of many lambdas that say no types, side by side, nested or in a block, is read in time that grows with the lambdas in it, where every such lambda looked again at all the ones read before it and the time grew with their square, and faster where they nest. Lambdas whose parameters say their types were never affected.
- A name declared again in many blocks or lambdas side by side is looked up, at each use, in steps that do not grow with them, and so is a variable declared after many blocks: each lookup went back over all of them, so the time grew with their square, untyped lambdas or not.

FIXED

- A text with many terms whose construction fails - members a type does not have, literals out of range - caught an exception for every such term before it was refused, where it now catches one: 100,000 literals too large for long took 0.6 s and 110 MB, now 10 ms and 2 KB; 100,000 unknown members 0.44 s and 92 MB, now 53 ms and 13 MB.
- Under Native AOT the first type name a text read threw PlatformNotSupportedException, since an assembly's references cannot be listed there; a scope there reaches every assembly the application has, all of which are loaded from its start.

CHANGED

- Some refusals of texts inside an if where a value is wanted, a block's last expression and a declaration whose type is inferred say something else, or name another place: an expected list may be worded or ordered differently ("Expected an expression." where a list of tokens was given), and a declaration that was read a second time in a form that could not stand - in the body of a lambda whose parameters say no types, or where the scope has a type named var - is refused where the text goes wrong rather than with the type error that second reading threw. A text that names a variable var and declares a variable as the else branch of an if in value position is refused there as a declaration where a value is wanted.
- Where the scope has a type named var, var x = …; and foreach (var x in …) are read only as declarations of a variable of that type, as in C#; a declaration refused as that is no longer read again as one whose type is inferred.

KNOWN ISSUES

- Interpolated strings nested in one another's holes, $"{$"{$"{x}"}"}", are read in time that grows with the square of the depth. The memory is linear. Bound the size of untrusted input.
- A chain of comparisons written as generics, a < a < a < … > b, is read in time that grows with the square of its length, because every a is tried as the start of a generic type's arguments first: 4,000 operands (about 16 KB) take about 0.4 s, 8,000 about 1.6 s. Bound the size of untrusted input.

0.3.0

Since 0.2.0. The language reads more of C#'s initializers, with, target-typed new and nullable types, refuses what C# refuses in them, and parses faster.

BREAKING CHANGES, and what to do

- Initializers are read as C# reads them, so texts 0.2.0 accepted are refused: an entry of a member initializer that is not Name = … (CS0747); an assignment as an element of a collection initializer, { 1, x = 2 }, { b.Capacity = 2 }, { x += 1 } - 0.2.0 read x = … as an assignment to a variable and added it (write the assignment in parentheses, { (x = 1), 2 }, to keep it an element); a member set twice in one initializer (CS1912); an initializer of the members of a property of a value type (CS1918); a collection initializer on a type that is not IEnumerable (CS1922); an initializer that assigns through a setter the text cannot call or a property with none (CS0200) or a read-only field (CS0191); an object creation that leaves a required member unset (CS9035).
- A switch expression with no natural type as the operand of a plain operator (1 + (x switch { … }), !(x switch { … })) is refused, naming the two arms that meet in nothing (CS8506), where it reached the operator's factory with no type. String concatenation still takes it, boxed to object.
- A member's own initializer, Items = { 1, 2 }, reads the member once for each entry inside it, as C# does, where it read it once for all; the tree is then a block of assignments, not a MemberInit.
- The public type ExpressionParser.ParserInput<T> is removed; nothing public took or returned it.
- ExpressionParser.SourceSpan is no longer public; nothing public took or returned it.
- ExpressionParser.Scan, the scanner of its lexer, is no longer public: the kind it gave was the grammar's own numbering of its tokens, which changed with the grammar. Migration: none in the package; a caller that cut text into tokens with it has no replacement.

NEW

- A trailing comma after the last entry of an object, collection or array initializer; empty braces as an object initializer that sets nothing (new List<int> { }, Items = { }); indexers among members (new Dictionary<int, int> { [1] = 2 }), built as a block of assignments in C#'s order.
- new[] { 1, 2L }, typed by the one type its elements convert to (CS0826 where there is none).
- x with { Name = value, … } over a record class or a struct (CS8858 for any other type); with stays a name a variable may have.
- new(…) with its type left out, wherever the place it stands in says the type: a declaration, a member or element of an initializer, an argument, a return, a cast, a throw, a ?: typed by its place.
- T? as System.Nullable<T> in every type position; string? is string; int?? is refused (CS8629). After is and as, a bare ? is read as nullable only where what follows could not begin an expression, as C# reads it.
- A switch with no natural type converts to object as to any other target.

FASTER

- The parser reads with the immediate carrier, building the tree as it reads: against 0.2.0 on the release benchmark, accepted text parses about 40% faster (deeply nested text the most), and DotGram.ExpressionLanguage.dll carries 68% less IL. A text refused late is 38 to 71% slower, with about 4.3 times the bytes; one refused early takes about the time it did. The answers - tree, refusal, message, exception - are unchanged.
- Member initializers nested and never closed are read once at every level, where they were read twice (three quarters of a second at seventeen levels). A string left unclosed inside an interpolated string's hole, $"{x", is refused at once, where the time doubled with every further character.
- Interpolated strings nested in one another's holes allocate the same at every level, where every level held room for a quarter of all the text nested in it: 3,200 levels allocated 76 MB and now allocate 14 MB. The time still grows with the square of the depth.

FIXED

- A dotted name with more parts than any type in reach, generic or not, is refused in time and bytes proportional to its length, where it was quadratic, and worse on names new to the caches: a parameter typed by 800 parts after an unknown root took 59 GB and 143 seconds, a generic one of 1,600 parts 3.2 GB. The first such name in a scope counts how deep the types in reach go, once an assembly; a member chain on a declared name never does. A long member chain on a parameter is read in linear time as well.
- Generic arguments nested n levels deep, closed or not, allocate in proportion to n, where every level copied the text of the levels inside it (2.6 GB at 6,400 levels).
- A chain of conditionals whose branches meet in no type, b ? 1 : b ? 1 : … : b, and nests of switches and new() of that kind are typed in linear time, where every level asked the whole nest below it (1.9 seconds for 12,800 levels).

KNOWN ISSUES

- A lambda is never converted to an expression-tree type (Expression<TDelegate>): over an IQueryable, LINQ operators that take a lambda bind to Enumerable and run in memory, and Queryable's methods written out are refused.
- Interpolated strings nested in one another's holes, $"{$"{$"{x}"}"}", are read in time that grows with the square of the depth: 1,100 levels (about 5 KB of text) take about half a second, 3,200 levels about four seconds. The memory is linear. Bound the size of untrusted input.
- A chain of comparisons written as generics, a < a < a < … > b, is read in time that grows with the square of its length, because every a is tried as the start of a generic type's arguments first: 4,500 operands (about 18 KB) take about half a second, 6,400 about one second. Bound the size of untrusted input.
