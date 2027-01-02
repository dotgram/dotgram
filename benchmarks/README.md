# Benchmarks

Reusable handwritten parsers live in
[DotGram.Handwritten](../tests/DotGram.Handwritten/README.md).
The comparison and timing harnesses remain in this directory.

FIX message workloads and measured results are in
[`DotGram.Finance.Benchmarks`](DotGram.Finance.Benchmarks/README.md).

```console
dotnet run -c Release --project benchmarks/DotGram.Benchmarks
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --filter "*Url*"
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --against 9 200000
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --feed
```

Not run by CI. A number from a shared runner is a number about the runner, and a test
suite that fails when a machine is busy is a test suite people learn to ignore. The
project is in the solution so that it has to keep compiling.

`DotGram.ModeDiff <checkout> <out>` (not in the solution) is no timing: it lists where a grammar read over tokens
answers otherwise than the same grammar read over characters, and than the model of a refusal; its `Program.cs`
says what it reads and writes.

## The stand: every generated parser against its hand-written one

**Build first, then run the built dll through `Run-Announced.ps1` — never `dotnet run --project ...` for a timing.** `dotnet run` compiles the harness itself before `Main` gets a chance to run, and that compile is inside the window, on the stand's processors (2026-09-26, a 66-second gap of `dotnet run`'s own MSBuild nodes before `--stand`'s announcement, on both a stale-sha run and its correct rerun). Build through `Aside.sh` first, then hand the resulting `.dll` to `Run-Announced.ps1`, which takes the window and starts it under `taskset` on the stand's processors (below, *The window on this machine*):

```console
benchmarks/Aside.sh dotnet build benchmarks/DotGram.Benchmarks/DotGram.Benchmarks.csproj -c Release
pwsh benchmarks/Run-Announced.ps1 -Label stand -SlotMinutes 40 -Command dotnet, .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll, --stand, --repeat, 5
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand-compare before.json after.json
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand-check
```

The last two time nothing and need no window. The command lines below give the stand's arguments; every one that times is run the same way, through `Run-Announced.ps1 -Command`.

**A `-Command`/`-Arguments`/`-Sides`/`-Rows`/`-Property`/`-Projects`/`-Types` list called from bash arrives flattened, and a comma inside one of its own values needs to be doubled.** `pwsh -File` from bash hands such a list over as ONE string (`WindowLib.ps1`, `Split-FileList`), which is split back into its parts; a piece that is itself a comma list — an `--only`/`--aa-only` value — must write its comma TWICE, `a,,b`, so it survives as one piece rather than becoming two and shifting whatever came after it (2026-09-29: `--stand --only fix/Order.text,el/ladder` sent through `Run-Announced.ps1` from bash this way, with a single comma, read as `--only fix/Order.text` plus a stray element `el/ladder` taken as the output directory, and silently changed what was timed):

```console
pwsh benchmarks/Run-Announced.ps1 -Label stand -SlotMinutes 40 -Command dotnet, .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll, --stand, --only, fix/Order.text,,el/ladder, --repeat, 5
```

A check that this reconstructs the pieces without the bug (`--repeat`'s own five is unaffected, and the doubled comma between the two row ids becomes one, not two elements):

```console
pwsh -Command '. benchmarks/WindowLib.ps1; Split-FileList @("dotnet,path.dll,--stand,--only,fix/Order.text,,el/ladder,--repeat,5")'
```

prints `dotnet`, `path.dll`, `--stand`, `--only`, `fix/Order.text,el/ladder`, `--repeat`, `5` — seven elements, the `--only` value whole. Called from PowerShell directly rather than through `-File` (a quoted string with a comma of its own stays one array element there already), the doubled comma is not needed.

One run over FIX (a string, bytes in memory and a stream), the web's formats, the expression
language (by hand, on the tape and by the immediate carrier) and SQL:2023: time and allocation
per parse against the hand-written parser, the first call in a fresh process, what a lazily
streamed FIX parse holds, and what the generator took to write each parser, from the last
build's reports (`Stand.cs`, `StandWeb.cs`). `--stand-check` holds every row's readings to one
another and times nothing: run it after writing a row, before asking anyone for a quiet machine. Every row checks that its readings answer the same before it is timed, and a
round a generation 1 or 2 collection fell inside is redone rather than kept. The process runs
on the stand's processors (0-7 and 16-23, put there by `taskset`; its header says where it ran,
and a run that was not pinned says so and is not quoted), and times a row of plain arithmetic in
every round, so that two runs taken on different days can be told apart from two parsers that
differ. Results go to `/ramdisk/build/dotgram/stand/<time>` (`stand.md`, `stand.json`), or to a
directory named after `--stand`; what is worth keeping is copied into `results/`.

It times; so it runs in a window (D147, below): with nothing else heavy running on the stand's half of the machine. A build on the other half still
shares the package's power and boost budget and the memory controller with the stand's half: beside a shared window it slows every row by about 7%
and widens the base's spread (measured below), and it has spoiled windows before (2026-09-19, 6-11% of a false fall; 2026-09-27, a pinned build
doubled the control). So a shared window answers "faster or slower, and by about how much" from a pair and its A/A, and a figure that decides
something small, or one compared with a run of another day, is taken in an exclusive window. The stand does not trust one run either: each run has its own control, a run whose control leaves 5% is
dropped and named, and the A/A rides beside each pair. Reports of the generator appear only for projects the last build
actually compiled: `--rebuild` rebuilds every grammar-hosting project first (with `-t:Rebuild`,
node reuse and the compiler server off) so the table is complete; without it, a project whose
report is missing is named in its own section, with why.

### The window on this machine (D147)

The machine is a Ryzen 9 5950X on Linux: two CCDs, and a core's two threads are logical processors N and N+16. **Timings run on the first CCD with
its siblings, processors 0-7 and 16-23** (the preferred cores are there), set by `taskset` on the process as it starts: on Linux
`Process.ProcessorAffinity` pins only the main thread of the process that sets it, and what it starts does not inherit it. The priority is not raised
(no privilege to), so every timing runs at the default one.

**A window is a lock.** The process that times holds `/ramdisk/locks/timing-window.lock` exclusively (flock) for as long as it times, and the kernel
lets it go when that process ends, however it ends; `timing-window.txt` beside it names the holder. Killing only the process that holds it (the
pwsh of `Run-Bdn.ps1` or `Run-Announced.ps1`) frees the window at once, while the processes it started may still be running: kill those too.

**A window is shared or exclusive**, and its announcement says which (`kind shared`, `kind exclusive`; one that names no kind is exclusive).

- **Shared** (the default of `Run-Announced.ps1`): nothing heavy runs on the stand's processors, and builds and tests go on beside it on the
  other CCD (8-15 and 24-31: every processor outside `DOTGRAM_STAND_CPUS`, or `DOTGRAM_ASIDE_CPUS`). `Aside.sh` runs its command at once under
  `taskset` there; the window does not wait for the builds that are running, it moves this user's .NET processes that may run anywhere (a build
  started before it, a test host, a compiler server, an MSBuild node; not pwsh, not anything that does not load the runtime, not a process that is
  already pinned) to the other CCD with `taskset -a`, and its quiet check reads only the stand's processors. When it closes it puts those processes
  back on every processor, and with them any compiler server (`VBCSCompiler`) left on the other CCD: a server outlives the build that started it,
  and the builds after the window would compile on half the machine.
- **Exclusive** (`Run-Announced.ps1 -Exclusive`, `DOTGRAM_WINDOW_EXCLUSIVE=1`, and every window of `Run-Bdn.ps1`, `Run-BdnQueue.ps1`,
  `Gate-Generation.ps1` and a stand run started by hand): **nothing heavy runs, on either half**. `Aside.sh` waits while it is open, and it waits
  for the commands `Aside.sh` runs to end before it opens.

Builds and tests started by hand or by a script are best run through `benchmarks/Aside.sh`, which holds `/ramdisk/locks/timing-builds.lock` shared
while its command runs:

```console
benchmarks/Aside.sh dotnet build DotGram.slnx -c Linux
benchmarks/Aside.sh dotnet test tests/DotGram.Tests/DotGram.Tests.csproj -c Release
pwsh benchmarks/Window.ps1        # IDLE, STALE, WITHIN or BUSY, and who holds it
```

A window (`Run-Announced.ps1`, `Run-Bdn.ps1`, `Run-BdnQueue.ps1`, `Gate-Generation.ps1`, and a stand run started by hand) takes the window lock.
An exclusive one then waits at most twenty minutes for the builds that hold the builds lock to end, naming them (from `/proc/locks`). Then the
quiet check, the safety net for a heavy process that did not go through `Aside.sh`, another project's build among them: exclusive, above 6% of the
machine in use over three seconds, or a build tool above 0.15 core; shared, after moving the .NET processes aside, above 6% of the stand's
processors (read from `/proc/stat`), or a build tool that may still run on them. It says what is busy and waits, for at most twenty minutes, and
then refuses (exit 5). `Run-Announced.ps1` writes into `run.txt` the kind of the window, what it moved, and how busy each half was, on average,
while the command ran, so that a reader knows what ran beside the timing. The timing scripts are Linux-only: no Windows machine takes timings, and CI does not run them.
A process started inside a window inherits `DOTGRAM_WINDOW_HOLDER` and is inside it: a `--stand` run started by `Run-Announced.ps1` announces
nothing of its own, and an `Aside.sh` inside a window runs at once. The directories are `DOTGRAM_WINDOW_DIR` (the locks), `DOTGRAM_SCRATCH` (output,
`/ramdisk/build/dotgram`) and `DOTGRAM_STAND_CPUS` (the processors) when they are set.

**What a build on the other CCD costs a timing** (2026-10-15, an A/A of one build of 31970005 against itself on 14 rows of `sql/` and `tsql/`
(the `.bool` row left out), `--repeat 5`, the stand on processors 0-7 and 16-23; the load a loop of
`dotnet build DotGram.slnx -c Linux --no-incremental` and the `DotGram.Tests` run, started a minute before the timing; each condition taken
twice, in the order idle, shared, unpinned, idle, shared, unpinned):

| condition | rows slower than the first idle run (median, range) | median \|A/A change\| (max) | median A/A range over the runs | median base spread | control | clock of the stand's busiest core (average) | busy processors, stand's CCD / other CCD |
| --- | --- | --- | --- | --- | --- | --- | --- |
| exclusive, idle | — | 0.8% (3.6%) | 5.9 points | 3% | 41.6-42.1 ns | 4712 MHz | 2.1 / 0.1 |
| exclusive, idle | +1.4% (-1.4..+4.7%) | 1.1% (3.8%) | 5.8 points | 4% | 41.4-42.2 ns | 4722 MHz | 2.1 / 0.1 |
| shared, the load on the other CCD | +7.4% (+4.3..+10.0%) | 1.8% (5.5%) | 6.0 points | 8% | 44.1-45.9 ns | 4449 MHz | 1.2 / 8.1 |
| shared, the load on the other CCD | +6.2% (+0.7..+14.8%) | 1.1% (3.5%) | 4.8 points | 5% | 44.2-46.5 ns | 4437 MHz | 1.2 / 8.7 |
| the same load, not pinned | +13.6% (+4.1..+24.1%) | 2.6% (7.2%) | 9.1 points | 28% | 43.4-46.7 ns | 4439 MHz | 6.8 / 4.2 |
| the same load, not pinned | +15.6% (+4.2..+29.8%) | 2.5% (4.9%) | 9.8 points | 26% | 42.5-44.9 ns | 4513 MHz | 6.0 / 4.0 |

A build on the other CCD makes every row about 6-7% slower at once, and most of it is the clock: the package's boost falls by about 270 MHz
(5.7%) when the other CCD is busy, and the control moves by the same 7%. What it does not do is move one side of a pair against the other: the
A/A of a shared window is as tight as an idle one's. Unpinned, the scheduler puts much of the build on the stand's CCD (the preferred cores
are there), and the rows move by twice as much and the base's spread grows eightfold. So: a pair read against its A/A may be taken in a shared
window; a figure read alone, compared with another day's run, or an effect of a few percent is taken in an exclusive one. (The idle runs had
another session's test host running on the stand's CCD, about one processor; the shared window moved it aside.) The reports, the clocks and
the table row by row are in `results/shared-window-2026-10-15/`.

Timings here are for trends, and counts decide (D147): a periodic run of the stand is compared with the last one in `results/`, taken the same way.

### Medians, not runs

```console
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand --repeat 5
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand --only fix/Order.text,el/ladder --repeat 5
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand-paired beforeDir afterDir --repeat 5
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand-paired beforeDir afterDir --first --only sql/
```

A before and an after are quoted as medians of at least five runs, even on a quiet machine:
one run of the stand spreads 4-16% from the next there, and on a machine other people build on
a single run has been 85% off (2026-09-18: 56 runs under a build, medians within +-4% of the
quiet ones, single runs to +85%). `--repeat N` takes the run N times, each in a process of its
own, and reports each reading's median. A run whose control is more than 5% off the median of
the controls is dropped and named; fewer than three kept and it refuses to say a number
(exit code 3, on stderr). `--repeat` asked for fewer than three refuses at once, before running
anything, since fewer can never keep three: `--repeat 2` and `--repeat 1` behave differently
here, and only the first is this refusal — `--repeat 1` (or no `--repeat` at all) is a single
run, which never claimed a median. The control sees a machine that is busy, not every kind of
interference: a run can keep a clean control and still have one row 50% off, which is what the
other runs are for. The spread column of such a report is the base reading's spread between
runs, which is the one to hold a change against.

A check that this refuses cleanly rather than crashing (2026-09-29: `--repeat` below three threw
an unhandled exception, an undocumented exit code, and a stack trace instead of the message
above):

```console
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand --repeat 2; echo "exit $?"
```

prints one line to stderr and `exit 3`, nothing else — no stack trace, and no run of the stand
in between.

### T-SQL read through the bridge, and after it

From the commit that switched T-SQL's entries to the common tree (`DotGram.Sql.Ast`) until the rules built that tree
themselves, each entry read the old tree of `SqlSyntax.cs` and carried it across, reading the words the old tree
drops from the text at the old nodes' places, and every T-SQL row of the stand was slower and allocated more for it:
measured on the switch, an accepted reading cost two to three times as long and three to five times the bytes, and a
refusal only what locating costs it.

| row | before ns | after ns | change | before B | after B |
| --- | ---: | ---: | ---: | ---: | ---: |
| tsql/select-join | 3,004 | 8,018 | +167% | 2,984 | 13,512 |
| tsql/select-long | 11,682 | 35,694 | +206% | 11,504 | 54,688 |
| tsql/update-subquery | 2,383 | 7,563 | +217% | 2,360 | 12,352 |
| tsql/insert-values | 1,654 | 4,163 | +152% | 1,984 | 6,528 |
| tsql/create-table | 3,105 | 8,867 | +186% | 4,728 | 16,392 |
| tsql/conditions1000 | 211,203 | 502,573 | +138% | 344,384 | 905,040 |
| tsql/columns1000 | 145,253 | 293,300 | +102% | 232,480 | 681,821 |
| tsql/script400 | 299,684 | 839,363 | +180% | 400,000 | 1,494,440 |
| tsql/refused-late | 2,635 | 2,798 | +6% | 2,488 | 2,488 |

The carriage is gone: the statement, query and source rules build the common tree in their actions, and since
2026-10-18 the value rules too. Against b804fd08, the last commit before the query and source rules did (paired, a
shared window, five runs each with the A/A beside them), every row that reads is 15-37% faster and allocates a third
to a half less (select-join 7,796 to 5,700 ns, 13,512 to 9,024 B; columns1000 274,806 to 185,828 ns, 681,821 to
329,127 B), and the two refused rows are slower: refused-early 1,084 to 1,391 ns and 920 to 1,728 B, refused-late 2,744
to 3,839 ns and 2,488 to 4,496 B. A refused text builds what it read before it stopped, and that is now the common
tree's values, and a query's records with its node. The T-SQL rows are still not set against figures taken before
the switch: the rows that read moved by the whole of the carriage both ways, and a figure from before it says nothing
of today.

### A short probe in a cold process overstates its first rows

For about the first 300 ms of a process everything runs several times slower: finance-24 measured a refused media type at 220 ns
there and at 42 ns for the rest of the same process, and the same row put first and last in a list at 222 ns and 51. It is not tiering
(the picture is the same with `DOTNET_TieredCompilation=0`) and not the collector (no generation 0 collection in the run), and the cheaper
the reading, the more it suffers. A probe of a second or less on a fresh process therefore overstates its first rows, by about five times on a
reading of tens of nanoseconds, and is not to be read as the cost of the parser; the stand warms every reading until it is stable before it
times it, and `--only` on one cheap row is the case where a short run is still not a full run's number (below, under `--only a,b`: it can
overstate the control enough to trip the harness's own comparability guard and refuse the run outright, not only the row). Read another
session's short probe with that in mind.

### What an order for a pair is asked, and what the report says when the answer is no

Before a pair is taken on a change to a named place (a walk, a clear, the comparison of a literal), four things are asked of whoever orders it, and the report says what was not answered:

1. **The commits, read from git at the moment they are written.** The parent of `sha` is `git log -1 --format=%P sha`, and the range between the two is checked for other commits that touch `src/`; a pair against a commit that is not the parent carries the others' changes (2026-09-20: 39d7d356 was named against a commit three source commits earlier).
2. **How many times the rows reach the place.** A row that reaches it twice can move by nothing whatever the change does, and its zero is no result. 7f59a2d2 (guards named in one walk) was ordered with T-SQL rows as its criterion, and those rows ask the guards two or three times a parse, none merged; the zero of the pair meant "nothing here to measure" and would have been read as "the change does not work" (D45). A count costs minutes and a window costs tens of them. If there is no answer, the header of the report says that reachability was not checked, so that a zero is not read as a negative result; and a row that does not reach the place is written in the report as "does not reach", not left as a number.
3. **Which rows are controls by construction** (their emitted code is byte for byte the same on both sides), so that a movement there is read as the floor of the window and not as an effect.
4. **The order of the sides is the order of the commits**, before the parent and after the change, and a pair of two branches of one commit is made with `Build-Side.ps1` and carries its emitted-code hash in the header.

### The A/A of the parent is taken with the pair (D50)

`--stand-paired before after --only a,b --repeat N` takes, after each run of the pair, a run of `before` against itself on the same rows in the same slot, and the report prints the pooled A/A beside each row (median change and range over the runs, the last column). `--aa-only x` names the rows of the A/A alone, a subset of the pair's, for a pair on many rows; `--no-aa` is the order declining it. A run that names no rows takes no A/A, and the header of its report says in bold that none was taken and that no row of it is quoted as an effect. A pair whose two folders are one takes none (it is an A/A itself). The pair and its A/A have the same number of runs: when the limit comes inside an A/A run, the pair run it belongs to is left out too. It doubles the runs of a window, not its builds.

### The order of the readings in a round (changed 2026-09-20)

A row is read round by round, each reading once a round. Until 2026-09-20 a round was forward and the next reversed, which for the three readings of a paired row (the base, `before`, `after`) puts `before` in the middle of every round and `after` at the two ends: the position of a reading was a difference between the sides. The architect asked whether the pair has the position shift expr found in the three-arm form (fd9e6d6e); it had this asymmetry. Now the readings rotate by one place each round and the order is reversed every n rounds (`InRound`), the number of rounds a multiple of 2n (at least 8), so every reading stands in every place equally often. Rows measured before this date were read the old way.

**It did not remove the bias.** The A/A of one build (u1-0 against itself, nine runs, control 31.1-32.2 ns) after the change: `web/url.relative` +1.5% [-0.3..+4.2] (8 of 9 positive), `url.relative-dot-colon` +3.3% (8 of 9), `url.relative-letters` +3.4% (7 of 9), `url.ipv4` +3.3% (8 of 9), the other url rows -3.1% to +0.1%. **With `DOTNET_TieredPGO=0` the same A/A reads** relative 0.0%, dot-colon +0.3%, letters +1.5% [-1.0..+3.8] (6 of 9), refused +2.4% (9 of 9), the others -0.4% to +1.9%. So the position in the round was not the main cause; the remaining gap goes with the dynamic profile: the two sides of a pair are two loaded copies of the same DLL, each compiled and profiled by itself, and a copy's code can settle a few percent apart from its twin's. That is a hypothesis with one experiment behind it (`results/aa-rotation-2026-09-20/`); the A/A stays a part of every pair for this reason.

### On a short row the second reading of a pair sits above the first, on one build: read a pair with the A/A of its parent

A pair reads its two sides round-robin in one process, and on a short row (tens to a few hundred nanoseconds) **the second reading has read a few percent above the first even when the two sides are the same build**. The A/A of the parent (`--stand-paired sideX sideX`) on 2026-09-19 and -20: `fix/slope-0.text` +10.5% on 28 ns (4 of 4 runs), `fix/slope-0.log-text` +5.3%, `fix/One.text` +2.4% to +3.3%; `web/url.relative` +3.9%, `url.relative-dot-colon` +1.9%, `url.relative-letters` +4.7% [-3.8..+12.1] on 180, 160 and 216 ns; on the long SQL:2023 rows the sign was not the same: `select20` +3.2% in the A/A of a93e06a8 and **-2.9% [-6.5..+2.2]** in the A/A of d2e10448 (9 runs, control 31.0-31.4 ns), `nest8` -5.4%, `values`, `column` and `arithmetic` -1.8%, so the second reading sits above on the short rows and can sit below on the long ones. An effect is read as its excess over the A/A of the same rows, in percentage points. A pair of a change that costs 2-5% of such a row cannot be told from the position: the letters row of a relative reference read +5.8%, 9 of 9 runs positive, and its A/A read +4.7%, so the pair could neither confirm nor refute a model of +12 ns. finance-24 separated the two by building his code twice, with and without the change, and alternating the order of the sides between rounds, which finds an effect of 6.5 ns there. **So: a pair on a short row is not read without the A/A of its parent beside it, and a change whose whole effect is a few percent of a short row is measured with the sides alternating in order, not with a sign.** The cause of the position is not known here (the cold start of the process was excluded by the warm-up, and the order of the rounds is turned in each round).

### Small whole numbers: the range, and no ratio between overlapping ranges

A figure that is a small whole number (kilobytes held above the live heap, methods compiled by a first
call) moves in steps of a few units, and the median of five is then a vote between two values that both
sides produce, not a measurement: on 2026-09-19 the same pair, 55c46da6 against 6f3fa138, read the
held memory of a stream twice and gave a ratio of 1.23 on one row the first time and 1.00 the second, and
1.53 and 0.46 on two others (`benchmarks/results/pairs-2026-09-19/fix-off-tape-6f3fa138/`). So
`--stand-held`, `--stand-held-whole` and the paired first calls print each such cell as the median and then the
smallest and the largest of the runs. **When the ranges of the two sides overlap, the ratio is not quoted at all**: it
is not a small effect but no effect, and the held tables leave the cell blank there. What is quoted instead is
the claim that does not depend on it (for held memory, that no side's figure grows with the input). The code
sizes of `DotGram.CodeSize` are the same on every run and have no range.

`--only a,b` keeps the rows whose id contains any of the pieces, and leaves out the first
calls, the streamed run and the generator's reports, so that some rows can be looked at in a
minute. Its absolute numbers are not a full run's: the hand FIX parser reads `fix/Order.text`
at 940 ns in a first short run and at 670 in every other, so a short run is compared with
another short run and never with a full one — see "A short probe in a cold process overstates
its first rows" above, of which this is the general case. **One row alone is the extreme of
it, and can take the control down with it**: `el/untyped` alone read its own control at a
consistent 142-150 ns against the usual ~31.5 (2026-09-27, expr/stand), tripping the harness's
own 20%-comparability guard and refusing to quote anything, on a machine that was otherwise
quiet — not disturbance, just too short a process to warm even the control. Widening to the
row's whole family (`--only el/` rather than `--only el/untyped`) fixed it; the row of interest
is then read out of the wider result. `--stand-check` times nothing and holds every
row's readings to one another. `--stand-paired --first` takes the first call of each reading of
each row in a fresh process each, median of five, before and after.

**A pair of two branches, not of two commits.** A folder of DLLs is made by `benchmarks/Build-Side.ps1 -Name x -Commit sha [-Property Name=value ...]`,
which builds the five libraries of a commit in a worktree of its own, with the build properties given (rebuilt from scratch, so that the generator runs
again with them), as a build (it waits while a window is open and holds the builds lock while it builds), and writes `build.txt` beside the DLLs: the commit and the properties. Two folders of one commit built with one
property flipped are a pair of the emitted code's two branches on one platform, in one process and one profile, with nothing else different, which is
what a platform-dependent branch has to carry (the architect, 2026-09-20; a pair of the netstandard2.0 and net10.0 builds differs by polyfills and
other conditional code too, and is not offered as the price of a branch). The report of a pair prints both sides' `build.txt` in its header. The generator
reads such a property only where a branch is written to; the name of the first is not yet chosen.

`--stand-paired-check beforeDir afterDir [--only a,b]` holds a pair's rows to what they say and to one
another and times nothing, so it needs no window. A side that was given `DotGram.Benchmarks.dll` has the
`config/*` rows: the document grammar of `Documents.cs`, at that side's own build of it. Config has no
hand-written parser, so its base reading is this process's own `Config.Read`, named `control`: a constant to hold the
pair against and no reference for the generated code.

**The base of a paired row is named for what it is**, in the `base` column of `paired.md` and in the JSON: `hand` is a
hand-written parser (`DotGram.Handwritten`), `scriptdom` is Microsoft's ScriptDom, and `control` is this process's own
build of the same generated parser (or of the same form), which no ratio may be read as a comparison with a hand-written
one. The columns are `before/base` and `after/base`. Until 2026-09-19 the base was called `hand` everywhere and the header said
so: `web/media-type.params1000 ... 0.98x` under `before/hand` was the generated parser against another build of itself
(the critic's Q4), and `tsql/columns1000 ... 0.30x` was over ScriptDom. The pairs filed before that day keep the old name in their files.

The largest size of each series of the linearity family is a row of the paired stand too: `fix/orders400.text`,
`fix/slope-1600.text`, `tsql/columns1000`, `tsql/conditions1000`, `tsql/rows1000`, `web/json.array10000`,
`web/json.object10000`, `web/url.path1000`, `web/media-type.params1000`, `web/sf.list10000`, and, for the
expression language, `el/terms100` and `el/terms1000`. A change that costs more at ten times the size than at one
tenth shows in the pair of the commit that does it: 584a7c1f made the tape quadratic in a list's terms, and no pair
saw it because no row was longer than twenty terms. `--el-terms dir...` reads the tape at a thousand terms of each
directory's build, unpinned, for a bisection on a busy machine (good for an eightfold effect and for nothing finer).

The forms of the published API that no row read (`StandForms.cs`) are rows of the paired stand, and the paired stand
only, so a baseline of one is a pair of a side against itself: `sql/select20.at` and `sql/select20.window` (the
positional `(string, at)` and window `(string, at, length)` forms, over a text with a statement before the one read),
`tsql/insert-values.at`, `sql/select20.scan`, `sql/conditions100.scan`, `tsql/select20.scan` and `el/ladder.scan` (the
token scanner, looped over a text: how many tokens), `fixmsg/Order.parse-stream`, `.parse-reader` and `.parse-span`,
`fixmsg/Order.read-stream100` and `.read-reader100` (`ReadMessages`, lazy, over a hundred concatenated wires),
`fixmsg/Order42.{parse,strict}-string`, `Order50.{parse,strict}-string` and `Report50.{parse,strict}-string` (the string
door of FIX 4.2 and FIX 5.0 SP2 alone, and the door and then `Validate` against the version's default schema; the report is
a TradeCaptureReport whose sides carry parties and whose parties carry sub-parties, three levels of the walk where an order is
one),
`fix/Order.span` and `feeds/streaming.1000` (`StreamingFeedReader.Read(TextReader)`, walked). A span cannot be handed to
`MethodInfo.Invoke`, so the two span forms are called through a dynamic method that makes the span from a string first.
The base of these rows is a `control`, this process's own build of the same form, and no reference (two are a `hand` parser and one is `scriptdom`, by what each constant is).

The five Web formats that had no row (finance-24, the critic's Q5) have one accepted and one refused row each in both stands,
`web/content-disposition.{full,refused}` (RFC 6266), `uri-template` (RFC 6570), `forwarded` (RFC 7239), `link` (RFC 8288), and a
`web/json-patch.full` (RFC 6902) with no refused one, since a JSON Patch has no non-throwing text form and a refusal would time the
exception; `web/cookie.refused` too. The framework's own parsers are read beside the generated ones in the plain stand as
**references**: `reference-MailAddress` on `web/addr-spec.*`, `reference-MediaTypeHeaderValue` on `web/media-type.*` and
`reference-CookieContainer` on `web/cookie.*` (the cookie's Expires is in 2099, since a jar drops an expired cookie and the row must hold on any day). A reference is another library's reader, and it says how fast that reader is here, not what this grammar costs against a hand-written one. It does other work (`MailAddress` normalizes, a jar keeps the cookie) and
the report prints the word `reference` where a ratio would be, so that no one reads a yardstick out of it.

`--stand-held beforeDir afterDir [--repeat N]` reads what the stream form of each side holds while
it is walked: the live heap above what was live before, after a full collection, sampled eight
times over a walk, each input of each side in a process of its own (it times nothing, so it needs
no quiet machine, but like every stand mode it takes the window, so it is not run through `Aside.sh`). The inputs are a stream made as it is read (2,000,000 fields), memory
streams of a million and a hundred thousand plain fields, and of the same with every second field
malformed. The hand parser is read beside them; `--stand-held-one kept dir made-2000000` is the
control that keeps every field it meets (137 MB), to show that the reading would see a reader that
holds its input.

### Rows of a run share a profile

All the rows of one `--stand-paired` run are read in one process, so the runtime's dynamic PGO
has seen every one of them when it optimizes the code they share. A change that touches only some
forms of a parser can therefore look like a regression, or a gain, on the forms it does not touch:
the byte forms of FIX read +2.5..+6.5% slower in a run of 28 rows and -2.2..-5.8% faster in a run
of those byte forms alone, with the generated code of the byte path identical on both sides, and
flat (-1.3..+2.9%) under `DOTNET_TieredPGO=0` (2026-09-19). Read a change outside the forms it
touches against a run of just those forms and against the twin without PGO before believing it.

### The generator's time is a gate

Every full run holds the time the generator took per host to the previous base (`--against
previous.json`, or the newest `benchmarks/results/stand-*.json`) and names every host that
moved by more than 20% and by at least 100 ms, on a line of its own, `DEVIATION`, at the end of
`stand.md`. A commit that took T-SQL from 4 s to 86 s (2026-09-18) went unnoticed for an
afternoon; this is the line that would have caught it in the first run after it.
`--stand-gate now.json previous.json` prints it for two results already taken. It needs the
reports of a complete build, so a run for the record is `--rebuild`.

That comparison is history, not the gate to quote: the generator's milliseconds move with the
machine — the morning's base commit, rebuilt that evening, read 22-39% above its own report — so
a head is held to a base rebuilt in the same run. `benchmarks/Gate-Generation.ps1 -Base <commit>
[-Head <commit>]` rebuilds every grammar-hosting project (DotGram.Sql, DotGram.Examples, DotGram.ExpressionLanguage,
DotGram.Web, DotGram.Finance) in a worktree of each, base, head, base, head, on the same cores, and names every
host whose ratio of medians is more than 20% from 1 by at least 100 ms. Beside the hosts it holds the compiler's
own count of the generator (`-p:ReportAnalyzer=true`), one row per project and target framework, to the same
rule: a base older than the generator's reports (they arrived on 2026-09-17, so v0.1.0 has none) is held by that
table alone, and the report says so. It is a timing run: it takes the window itself, and its builds run on the
stand's processors.

Every host is read cold and warm. Cold is the generator's own report of a build in a fresh process, the JIT of the
generator included: what a build pays once per compiler-server process, and what a build with the server off pays every
time. Warm is the same compilation run again in a process that has already run it, which is what a solution build (its
compilations share a server) and the IDE pay. `benchmarks/DotGram.GenerationWarm` takes it: built once from the head's tree,
it loads the generator each side just built, runs it over the project's own sources and grammars `-WarmRuns` (8) more times
after the first (`-WarmRunsSmall`, 48, for a project whose hosts together read below `-SmallMilliseconds`, 1000 ms, on that first
reading: a host that small is still tiering up and noisy at eight runs; the report says which hosts came from how many runs), with the compile cache off, and prints the generation report's figure per host and run. The first runs are still tiering
up (a host that settles at 90 ms took 750, 400 and 250 ms in runs 0-2), so a round's warm figure is the median of the
second half of those runs, and the warm table is held by the rule of the cold one, its deviations marked `(warm)`. On a small
grammar cold is two to three times warm, a third of it the generator's own JIT, so a cold ratio of a host of a few hundred
milliseconds overstates a regression that the warm one does not show: read both, and treat a deviation that is cold only as the
JIT's or the fixed costs' until the warm table agrees. `-WarmRuns 0` leaves the warm reading out. The worktrees stay under `/ramdisk/build/dotgram/gate` for the next run; remove them with
`git worktree remove` when done.

### The base of a row, and the regular expression

Every ratio in the report is taken against the row's first reading, which is the hand-written
parser wherever there is one. The web's formats have none — no one wrote RFC 3339 by hand —
so their rows (`web/*`) name the generated reading first and take their ratios against it; the
report says so above each table.

`tsql/*` (`StandTsql.cs`) is the other kind of row with no hand-written reading: Microsoft's
ScriptDom is the first reading and the base, a third party's parser, asked for the whole tree
of one statement, against the generated T-SQL parser without positions and with them
(`located`, the one to hold against ScriptDom, which always carries them). Five statements of
different shapes; agreement is that all three accept, and whether the trees say the same is
what `--roundtrip` and `--kinds` answer over the corpus. The long select is written in the
corpus's shape and not cut from it, since every fresh first-call process rebuilds the rows.

`feeds/stock-count.{small,good,broken}.{text,reader,reader64}` (`StandFeeds.cs`) is the stock
count of `DotGram.Examples` against `HandStockCount`: the string, and a `TextReader` at the
default buffer and at 64 characters, over the four-line count of the example's header, a
thousand good lines, and the same with every tenth broken. The stand references
`DotGram.Examples` for it, unlike the URL benchmark, which copies a grammar: a copy of an
example is a second parser to keep in step with the shipped one, and the hand parser
references the same example for the same value types.

Beside the parsers, a regular expression, where one can be written honestly:

| family | regex reading | what the pattern does less |
| --- | --- | --- |
| `fixmsg/*`: `Order.{parse,build}`, `Order44.{parse,strict}`, and `Order42`, `Order50` and `Report50` in their `-string` forms | N/A | the schema-checked message layer, generated alone (there is no hand layer; the paired stand holds this tree's own layer as the control). Each version reads its own wire -- the versions do not place the same fields in an order -- so these rows say what a message of that version costs and never that one version is faster than another (benchmarks/results/stand-fixmsg-versions-2026-09-25.md) |
| `fix/*.text` (plain rows and `slope-N`) | `regex-lesser`, `regex-compiled-lesser`: `(\d+)=([^\x01]*)\x01` | only the split into tag and value: no typed value, no length/data pair, no recovery. Held to the hand parser by field count, tag and where each value sits; a row with a binary pair or a malformed field has none |
| `web/url.*` | `regex`, `regex-compiled`: the pattern of `UrlBenchmarks` | three schemes, no relative references; held to RFC 3986's parser part by part |
| `web/date-time.*` | the ABNF of RFC 3339 §5.6 | no calendar and no leap-second rule (§5.7): it says yes to the thirtieth of February |
| `web/addr-spec.*` | the dot-atom form of RFC 5322 §3.4.1 | no comments, folding or quoted local part; held to `TryParseStrict` |
| `web/media-type.*` | RFC 9110 §8.3.1 | no case-folding, no unescaping of a quoted pair |
| `web/json.*`, `web/sf.*` | N/A | recursive languages: a regular expression cannot read them, so the row has the generated reading alone |
| `sql/*`, `el/*` | N/A | the same: a grammar of this size is not a pattern |

A pattern is built inside the row's first call, not when the rows are made, so the first-call
table charges it for its construction the way a user's first call would; and each is timed
interpreted and compiled. "Lesser" is in the reading's name where it does less work, so that
nobody reads `regex-lesser` faster than a parser as a win.

### The first call, by phase

`benchmarks/FirstCall` holds two small programs that take the first call of a parser apart in a
fresh process (sql-39's, adopted 2026-09-18): `fixfirst <directory> generated|hand|parse|build`
for FIX — the field parser, generated or by hand, and the message layer (`FixParser.ParseMessage`,
and `BuildMessage` over the fields already read; on a revision that still has them, `FixMessages`
and `FixSchema`'s type initializer on its own, which the program finds by either name) — and
`sqlfirst <directory> <TryParse method> <input>` for SQL:2023. Each prints the phases (load, the
type initializers, the first parse, the second) with their time, how many methods the runtime
compiled in them, and the time spent compiling; `fixfirst` also lists the methods with their IL,
from the runtime's events, which cost time of their own — the anatomy, not the time, which
`--stand-paired --first` gives. The directory holds the DLLs of the build to look at.

### Linearity

`linearity` (`StandLinearity.cs`) times every parser that reads a long input at three sizes ten
times apart — the stock count, FIX orders and fields, JSON, a URL path, media-type parameters, a
structured list, the lists and fields of the Web (email addresses, `Accept`, `Forwarded`, `Link`, cookies), a feed, SQL conditions, rows and columns, an expression — and prints the exponent
of each step, `log(t2/t1) / log(n2/n1)`, flagging a series above 1.2. Three points ten times apart can straddle a step: the
`accept` series flagged an exponent of 2.07 that was a cliff between 3,000 and 4,000 ranges (a pool that stopped keeping the parser's arena), flat on
either side of it; a flagged series is taken again at more points between the two sizes it flagged on (`accept, between`) before its exponent is believed. Rough: one process, no
window, a few hundred milliseconds a cell. It exists because the stock count's generated parser
counted newlines from the start of the input for every rejected line and no row noticed until one
held a thousand of them. Beside each exponent it prints the KB a call allocates at each size and the
generation 2 collections a call causes at the largest, because a growing list on the large object heap
raises the exponent without the algorithm being wrong: a series above 1.2 is `GC` when its allocation is
linear and generation 2 collected, `ALGORITHM (allocation)` when the allocation grows faster than the
input, and `ALGORITHM` when the time does with neither.

### Refusal ladders

`linearity-refused [part of a parser or shape]` (`StandRefusals.cs`; `linearity` runs it after the accepted
ladders) times a refusal, not an acceptance. A series is a head that grows (a run of literal characters, a list of
items, a chain of terms, records) and a tail no reader can finish (an unclosed `{`, `<`, `"` or `(`, a dangling
operator, a bare `@`, a cut record), so that the input is refused after the head has been read; it asserts that the
input IS refused, and a series that is accepted is reported as a fault of the series, not counted as a pass. It
exists because two shipped readers were exponential on a refusal (`(A+)*` over an atom: a URI template and an
address list, 3.2 s at twenty-four characters and 107 s at twenty-eight) while every ladder above covered accepted
input only, and a refusal is sent by anyone. The bar is therefore harder than the accepted ladders': an exponent
above 1.10 is a defect, from 1.5 it is called quadratic and from 3 explosive; the exponent is the MEDIAN of the pairwise
slopes (Theil-Sen, pairs at least twice apart in size) over the largest sixteenth of the ladder, each ladder walked twice and the
faster reading of the two taken at every size (the price is time: the whole `DotGram.Tests.Slow` project went from 105 s to 167 s when the ladders were walked twice, so a slow suite that is "half again slower" since 2026-09-20 is this and not a regression; the first pass warms the tiering; a fresh process reads a curve flatter than a warm one, and a
least-squares line was moved to an exponent of 45 by one stalled call at the largest size on a loaded machine; the median is deaf to a third of the points
being wrong, which is not the case of a burst that lasts seconds), and the column beside it carries the time at the largest size
along it to 64 KiB of input, which is what tells a mild curve from a denial of service. The exit code is 1 when a
series is a defect or a fault.

The budget is what makes it a guard and not a wait: sizes grow by a quarter from four (a shape that doubles for
every character rises sixteen-fold a step, not sixty-five-thousand-fold), the first call at a size is a probe on a
thread of its own that is given up on after 2 s (the abandoned call runs on until the process ends), and a ladder
ends at the first call over 20 ms twice. A constant part of a head can itself be the run: the first version began
its first series with a 24-character literal prefix, which was the whole explosion, and hung. The entry points that
have no ladder are printed under the table; that list is half of the result, and it is what a static search of the
grammars has to cover. A detector is calibrated on the defects already known before its silence is believed: run it
on a tree from before a fix and it must find what the fix removed.

The series and the runner are one file, `RefusalLadders.cs`, written once in the benchmarks and linked into
`DotGram.Tests.Slow` (`RefusalGuardTests`), so that the audit (this mode, which prints every series) and the guard
cannot drift. The guard holds each series to `tests/DotGram.Tests.Slow/RefusalBaseline.txt`, which writes down the
class each series was measured at (`parser | shape = Linear | Superlinear | Quadratic`, or `Unstable # reason, date`) and is asymmetric on
purpose. It FAILS on what noise cannot forge: the reader threw, the input is no longer refused, the series is missing from the file, a call had not
finished in the watchdog's two seconds, and an explosion, meaning an exponent of 3 and more on every one of three runs WITH the ladder ended by its
budget at 512 units or fewer (all nineteen known explosions end at 10 to 22). A series that is only WORSE than its class (linear to 1.20,
superlinear to 1.60) is measured again, twice at most, and if it is worse every time it is SKIPPED with the message `REPORT ONLY, not failing`, and
a series that was worse and is within its class on a later run is reported as FLAKY: an exponent measured in milliseconds on a shared machine
is not a gate (spread of an unchanged build, 2026-09-20: on a quiet machine 99 of 101 series never changed class over five runs and the median range of
the exponent was 0.01; on a loaded one four flipped, and one series read 10.07 once against 0.94 in the other four). `Unstable` is for a series whose class flips between runs of one build (today
the two SQL:2023 rows with two cliffs in the tail, where the exponent is the wrong summary of a step): it is measured and reported, never fails on its exponent,
carries its reason and its date in the line, and at most four may be held so (`Few_series_are_held_as_unstable`): if the number grows, it is the instrument that
is decaying. A series that is better than its baseline passes and says so, and the file only ever tightens.

The baseline is written by the guard's OWN process and signed in the file (estimator, process, commit, date): `DOTGRAM_RECORD_BASELINE=<file>` on the
test exe appends one line a series, the worst class of three runs, and asserts nothing. A class taken in the audit's fresh process is another number, and one taken
from an older binary writes down as normal what has since been fixed. `linearity-refused --baseline` prints lines too, for reading, not for the file. Every report of a measurement names the commit its
binary was built from (`Built from ...`, and the plain and paired stand's headers): a binary has no date that shows it.

### What a parser still holds: `--stand-retained`

`--stand-retained dir [dir...] [--only a,b]` (`StandRetained.cs`, `StandPools.cs`) prints, for each row and each side in turn, the managed heap that stays reachable after the row's reading has run once, twice (full collections either side of it), and after eight and sixteen further small parses (`sql/select1`, `el/ladder` for the lexer rows) with no collection among them, and then after eight more with a collection after each. Beside them, the bytes the second call allocated. It times nothing, so it needs no window. It exists because a change to what a pool keeps has two sides, the bytes a call no longer allocates and what the pool now keeps resident, and a pair that prints one cannot price the trade (architect, D97). A side's retention is measured against the heap just before it, so the sides run one after the other in one process. **Run one row per process** (benchmarks/Stand-Retained.ps1): the pools are thread-static and shared by every row of a process, so what a row retains depends on the rows that ran before it (2026-09-20: four rows read "kept less at the same allocation" in a multi-row run and were identical alone; a store parked by a big row was handed to the next).

**Read the column with a collection after each small parse for whether a pool lets a store go.** A store that is let go of is held only by a weak reference, and the next rental takes it back if no collection has run in between (that is the design: "until the memory is wanted elsewhere"). Eight small parses without a collection among them therefore cannot tell a released store from a retaken one: a store let go at the sixth parse is rented again by the seventh and is strongly held at the eighth (2026-09-21: the SQL:2023 cliff rows of e93675cc read "does not fall after eight or sixteen" in that column and fell from 20 MB to 3 MB in the one with a collection after each). A real program's collector runs between parses, and the last column is the reading that means that. **The small parses are of the row's own entry** (`sql/select1` and `el/ladder` are whole readings of the entry the row reads), and only that entry's readings age a store by a whole round each: a store remembers the entry whose reading last used its room, and another entry's readings (a part of a text read from a position, say) age it by their share of a round, so it is kept through them until they have used, between them, about as much room as it holds, or until 4,096 of them have come, whichever is first: each counts at least 1/512 of a round. After one reading of a lambda of half a million tokens (the size `el/parse-500k-tokens` reads) the tape, the direct value store and the token buffer go after 4,096 readings of a five-character assignment from a position, whether each is of a new text or of the same one read again (without that floor: 2.9 million, 0.5 million, and 37 thousand new texts or never for the same text; 2027-01-02). So many tiny readings of another entry let a large store go to the weak slot in the middle of a document; a collection that lands before the next reading frees it, and the next large reading rebuilds it: at most once per collection per pool. The same entry's run is what a Markdown document of one leaf of 20,000 links followed by short leaves is, every leaf read by `ParseInlines`: 53.8 MB without a collection, and after one 66.4 MB with eight or sixteen short leaves and 53.8 MB with seven or twelve, since every eighth of them lets the inline value store go (2027-01-02).

**Two more columns are the steady-workload test: twenty more of the SAME parse, a collection after each, the heap read after each, the lowest and the highest.** A pool that lets go of room the parses have stopped wanting must leave alone a workload that keeps wanting it, and a release that fires on a steady workload gives the room up and takes it again: the lowest reading then falls below the retention of the second parse at the step where it fires. Lowest = highest to 0.1 KB is a workload left alone; a lowest far under the highest is a store demoted and rebuilt inside twenty identical parses. The table prints the low and the high and, under the row, the parses (counting the two the row began with) that read more than a kilobyte under the parse before it; a store smaller than about a kilobyte is under what the columns resolve.

Under each row four lines (after the first parse, after eight small ones, after eight more with a collection after each, after the twenty of the same parse) name what each pool holds on the parsing thread, read from the state by reflection and not from the heap (`PoolReadout`): every thread-static field of the parser's nested types (`_spare`, `_deeper`, `_large`, `_largeLetGo`, `_spareTokens`, `_largeTokens`), the number of stores it holds and the capacity of their arrays (elements, KB, the largest array). A weak slot whose target is alive has a tilde. `ArrayPool<T>.Shared` is not read; the readout is not free either: reading it caches reflection metadata, about 0.25 MB, so the KB columns of a run with the readout are not comparable with those of one without. Readings: benchmarks/results/retained-2026-09-21.

### BenchmarkDotNet as a timing window: `Run-Bdn.ps1`

A BenchmarkDotNet run is a timing, and it starts a process of its own for every case, so where the launcher runs says nothing about where a case was measured. `pwsh benchmarks/Run-Bdn.ps1 -Assembly <the built BDN dll> -Label <name> -BdnArgs '--filter','*X*'` runs it the way the stand runs itself: it refuses when BDN is asked to run in process, takes the window (above, *The window on this machine*: the lock, the wait for builds, the quiet check), starts `taskset -c 0-7,16-23 dotnet <dll> ...` (the workers inherit the processors; the script itself is not pinned, and sleeps between its reads), and **reads back, for every benchmark worker it can catch (`--benchmarkId` in the command line, a direct child of the run), the processors the kernel allows it (`Cpus_allowed_list`)**: a worker that is not on the stand's processors stops the run at once, exit code 4, and its numbers are not to be quoted. `run.txt` beside BDN's artifacts (`/ramdisk/build/dotgram/bdn/<label>-<time>`) carries the header: commit, processors, JIT variables, every worker read (pid, processors, time), the exit code, and the coverage, how many workers BDN executed (its own log) against how many were read. It builds nothing: build the assembly first, through `Aside.sh`, before the window; BDN compiles a generated project once at the start of a run, and that is the only build inside the window. BDN's own attempt to raise its workers to high priority fails here with a warning (no privilege), and they run at the default one. That build is the whole of what the benchmark project references, every grammar included, on sixteen processors, and it did not fit BDN's default limit of two minutes (2026-09-28, every case read NA): the script passes `--buildTimeout 900` unless the caller gives one. Called from bash, `pwsh -File` hands `-BdnArgs '--filter','*X*'` over as one string with commas in it; the scripts split such a string back into its parts (above, *The stand: every generated parser against its hand-written one*, on the doubled comma a piece needs for one of its own).

On Windows, 2026-09-21, the read-back was checked both ways: a worker of a default job read the launcher's mask, and a run with BDN's `--affinity 255` (a DECIMAL integer; `0xFF` is "defined with a bad format" and the run ends at once with BDN's help) was stopped with exit code 4. **A case shorter than the read interval (100 ms, and a dry job's cases are) is not read**: run.txt says "BDN executed 4 workers, 1 were read"; those others carry the inherited processors, which is a rule and not a reading, and a real run's cases last many seconds.

**BenchmarkDotNet does not run the dll it is given.** At the start of every run (every step of a queue) it builds a generated project that references the benchmark PROJECT, so it rebuilds the project and what the project references from the SOURCES as they are at that moment (2026-09-21: the workers of the FIX comparison ran a qfcompare.dll and a DotGram.Finance.dll built at 11:17 by BDN, not the 11:02 build the caller named; the sources were being edited during the window). Two consequences the script now enforces. First, **the state of what will be measured is read, printed and written into run.txt, never asserted**: the project directory (found above the assembly), the repository HEAD, the number of modified tracked files, the source files newer than the assembly, and a hash of the project's sources; `-Commit` is a sentence the caller may add and is printed beside the reading, never in place of it (it used to replace it, and hid a reading that said "uncommitted changes"). A quotable run REFUSES (exit 5) on a repository with modified tracked files or with sources newer than the assembly; `-Probe` lets a run through on such a tree and stamps it, and a probe's numbers are not quoted. Second, **the source hash is read again at the end of the step and a run whose sources changed during it FAILS**. A benchmark project outside the repository is untracked by design (the hash is what watches it); measure it from a frozen tree: a worktree of one clean commit with the project copied in, built once before the window, nobody editing or building in it until the window is closed.

`pwsh benchmarks/Run-BdnQueue.ps1 -Assembly <dll> -SlotMinutes <n> -Steps @(@{ Label = ...; BdnArgs = ... }, ...)` runs several BDN runs as ONE window: it takes the window once, calls Run-Bdn.ps1 with `-Within` for each step (no gap between the steps, the quiet check and the state check before every step), stops at the first step that fails and names what did not run (exit 7), and lets the window go once at the end. What was not run goes to a window of its own and is never shortened.

BenchmarkDotNet is for an ABSOLUTE number and for allocations, one process per case. It cannot give a ratio on this machine (three default-job runs were thrown away, above); every class that compares two things carries an A/A row, the same method under two names, and a ratio is read against that row's spread, which is the hour's and not a constant of the stand. Startup rows (a constructor read once) need a fresh process per sample, not BDN's warm iteration.

### Which carrier a grammar took: `--carriers`

```console
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --carriers [output]
```

Not a benchmark: it times nothing and builds nothing. It gathers, from the `*.DotGramReport.g.cs`
files that a build with `-p:DotGramReportGeneration=full` writes beside every grammar's generated
file, which carrier each grammar of the solution is read with — for one left to the generator
(`Auto`), Immediate unless that carrier refused a machine — what the gates say the tape would hold
back (`Replay` or the reader's), the reasons the build is told of it (GRAM5016, GRAM5012) and each
rule the gates name with its cause, and writes them into `docs/carriers.md` (or to `output`). Run it
after such a build: it reads what the last one left in every project's `GeneratedFiles` folder under `.build/obj`, so it is a run
behind main by construction. It is written, never edited. A change to what a grammar is told, or to
what the immediate carrier refuses, is measured by the difference in this file before and after it.

### A faster build leaves the JIT colder for what it measures next

One process, several shapes, each read a few times and the fastest kept. A change that makes the
EARLY shapes much faster stops them warming the code the LATER ones run, so the later shapes read
slower than they did before it — and a reader who did not change them sees a regression that is
not there. On 2026-09-26 a fix that read 400 nested blocks 8 to 11 times faster showed a
consistent 2 to 3 times REGRESSION on every shape that came after it, reproducible across three
alternating rounds; with `DOTNET_TieredCompilation=0` every one of those rows read exactly 1.00.
Either turn tiering off for such a stand or give each shape a process of its own — and a
regression only on what was NOT changed is the stand accusing itself.

### Tiered PGO

The stand's agreement check runs every row's readings on every row's input before anything is
timed, so the runtime's dynamic profile of a parser is taken over all of them, broken and
binary inputs among them, and then the timed rows run on that profile. A harness that checked
agreement on other inputs than it timed measured the generated FIX parser at 185 ns a field
where the stand had 140, for that reason (performance-ff, 2026-09-18). So a baseline is taken
twice, as is and under `DOTNET_TieredPGO=0`, and `--stand-compare` between the two shows the
rows the profile moves.

### `--stand-paired`: two builds, one process

```console
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --stand-paired beforeDir afterDir
```

`--stand-compare` runs `--stand` twice, in two separate processes, and compares the two
`stand.json` files afterward — which measures the two builds fairly only if nothing else
about the two runs differed. It caught a real regression as noise once (Q7.3, 2026-09-18:
Fix44's stream form, +10-13% two-process, +4% and every one of 16 alternating rounds
agreeing once measured properly) before `--stand-paired` closed that gap.

`beforeDir` and `afterDir` are two Release build output directories — each holding its own
`DotGram.Sql.dll` and `DotGram.ExpressionLanguage.dll`, loaded into two isolated
`AssemblyLoadContext`s in the one process running `--stand-paired`, so the same process can
call both builds' same-named types without collision. `DotGram.Finance.dll` is read the same
way `DotGram.Web.dll` already is, below: only a side that has a unified `FixParser` to reflect
on has FIX rows at all. A side without one — no `DotGram.Finance.dll`, or one built before FIX
had a unified door (v0.1.0: 93 per-message parsers, none of them this one) — loses every FIX
and `fixmsg` row and says nothing, the same trade as a side missing `DotGram.Web.dll`; every
other family still reads, and a pair against such a side is a pair of everything but FIX rather
than a pairing that refuses outright. Every row `Workloads()`
times is timed here too, alternating round-robin between `before` and `after` exactly as
`--stand` alternates hand and generated; a row where either side disagrees with this process's
own hand parser is refused before anything is timed, the same rule as `--stand`. SQL's
agreement drops the tree comparison `--stand` makes — an AST type loaded into one
`AssemblyLoadContext` is not the AST type loaded into another — for accept/refuse against
hand alone, the same trade `--stand` already makes for a row both sides must refuse.

Reflection reaches only the generated side; the hand-written parsers stay this process's own,
since a paired compare targets a generator change and the hand parsers do not move with it
(D1). **That does not hold for a change to a type both sides construct** — FIX's own field
class, for one (2026-09-18: FixField's compact header). There, hand needs its own before/after
build too, so use two full `--stand` runs and `--stand-compare` instead of `--stand-paired`.
The reflection a paired run does use is a real, if fixed, per-call cost quoted nowhere against
`--stand`'s own numbers, held constant by construction on both the `before` and `after` reading
of a row.
The comparison the ratio between them carries is exact; the absolute nanoseconds a paired run
prints are not `--stand`'s and should not be pasted beside them. Results go to `paired.md`,
same directory rule as `--stand`; it needs the same announced window.

The three projects build to three different `bin` folders, so `beforeDir` and `afterDir` want
their `.dll`s copied together first — there is no build option that puts them in one place.
`--only substring` keeps rows whose id contains it, for a cheap rerun of one row a full run
flagged, without paying for the other rows again; useful when a row's own spread is wide
enough that one run's number is not worth trusting on its own (2026-09-18: `el/refused-late`
read +16% in a full run and settled to noise, -4.5% to +0.7%, over four `--only` reruns).

## Parser resource baselines

`ParserResourceBenchmarks` measures repeated SQL92 conditions at 1, 1000, 10000,
and 50000 predicates. The larger inputs exercise the capacity limit on retained
stores; `MemoryDiagnoser` reports allocations, not the memory left in those pools.
`TinyParserBenchmarks` measures a scalar recursive reader with space trivia,
including first-character and final-character refusals. Setup verifies the expected
success and scalar value before any timing. These benchmarks measure warm calls;
they do not measure cold-process startup or fresh-storage cost.

For a quick baseline after a Release build, run the following in a separate
PowerShell process, without concurrent tests or builds:

```powershell
$env:DOTNET_TieredCompilation = '0'
dotnet .build/bin/DotGram.Benchmarks/release/DotGram.Benchmarks.dll --filter '*ParserResourceBenchmarks*' '*TinyParserBenchmarks*' '*ExpressionBenchmarks*' '*UrlBenchmarks.Grammar' --inProcess --launchCount 1 --warmupCount 3 --iterationCount 5 --iterationTime 100 --artifacts .work/strategy-audit/bdn-baseline
```

This short in-process run is a baseline for investigation, not a precise speedup
claim. Preserve its reports and compare candidates under the same runtime settings.
Use longer isolated-process runs to confirm small timing differences. Check the
ExpressionLanguage readings against each other with `--elbytes`, which verifies its
comparison corpus before printing allocations, and SQL:2023 with `--standard`, which
checks agreement line by line before it times anything.

## Why these exist

The architecture makes performance claims — `ReadOnlySpan<char>`, a state machine rather
than nested calls, `goto case`, no closures, no runtime parser graph, construction
deferred until a match is certain — and none of them were measured. A design rationale
that cannot be checked is a design rationale that drifts.

## Parser reuse

A parser on the engine owns reusable arena storage and exposes `RentParser`/`ReturnParser`
partial hooks, and the benchmarks here used to fill them in with a one-item thread-local
cache — kept in consumer code rather than hidden in the timing method, and safe under
reentrance, because renting clears the slot. Without reuse those benchmarks mostly
measured allocating and growing a new arena on every call.

Since 2026-09-03 none of them can: every grammar in this project is rendered by methods
throughout, and such a file has no arena, no `Parser` and no hooks to fill in — the tape
those methods keep is rented per thread by the generated code itself. The hooks remain
declared where the engine remains, and a consumer that had filled them in over a file
that has since gone direct loses them with the class, because what they rented, nothing
rents.

## The URL benchmark

`examples/DotGram.Examples/Formats/UrlExample.cs`'s grammar against the same language
written as a regular
expression, interpreted and compiled. The pattern is not a loose URL-shaped regex: it is
that grammar transcribed rule by rule, with the same character classes and the same named
groups, and **the run refuses to start until both sides agree on every input** — scheme,
user, host, port, path and query, part by part. A benchmark of two things that do not do
the same work is a number about nothing.

That check earned its place immediately. The first run failed on
`https://user@example.com:8080/a/b/c?q=1&r=2#top` because the transcription had `+`
outside the named group — `(?<user>…)+` captures the last repetition, so `user` was `r`
rather than `user`. Timing would have been perfectly happy to compare a correct parser
against a wrong pattern.

Both sides are asked for the parts, not for a yes. "Is this a URL" is a different and much
cheaper question than "what are its scheme, host, port and path", and the second is what a
parser is for.

Asked twice, because "the parts" turns out to be two questions and the two engines answer
them differently — one part read, and every part read. Both are timed, and the two tables
below are what each costs whom.

One of the five inputs does not match. A parser that is quick to say yes and slow to say
no is quick on the input nobody sends: refusal is where a backtracking engine does its
worst work.

### Current result

Windows, .NET 10, 2026-08-27, after the analysis work that closed the performance program
(`docs/internal/next.md`). Measured with `--against` rather than `DefaultJob`, for the reason under
"Which instrument, and why" below. Two independent runs agreed to within 0.1 on every
ratio. Indicative, not stable CI thresholds:

| input | .Gram | Regex | Regex, compiled |
| --- | --: | --: | --: |
| `http://example.com` | 104.4 ns | 636.7 ns (6.10×) | 315.0 ns (3.02×) |
| `https://192.168.0.1/` | 110.1 ns | 613.3 ns (5.57×) | 304.0 ns (2.76×) |
| `https://exa mple.com/` — no match | 54.1 ns | 469.2 ns (8.67×) | 121.1 ns (2.24×) |
| a 47-character URL with every part | 277.9 ns | 653.0 ns (2.35×) | 306.0 ns (1.10×) |
| an 84-character path of eight segments | 170.9 ns | 1312.7 ns (7.68×) | 479.9 ns (2.81×) |

**Faster than `RegexOptions.Compiled` on all five**, and faster than the interpreted pattern
by 2.4× to 8.7×.

**The 47-character URL is the one to watch, and it has been both sides of parity.** It was
1.12× before the predicted-dispatch change, 0.99× after — that change removes work on every
input and lost this one to profile-guided block layout anyway, which `docs/internal/next.md` records
under "What that change actually measured". Comparing a literal as one span put it back at
1.01×, and it stands at 1.10× today. A margin of a few per cent on this input is layout as
often as it is work, and is worth nothing without the `DOTNET_TieredPGO=0` check beside it.

### Asked for every part instead of one

The table above asks each side for one part, the host, and that is the pattern's shape of
question rather than this project's. `Group.Value` records where a capture was and cuts the
string when somebody reads it, so one group asked for is one string built. A publication
hands back a record with all seven parts already inside it, so one part asked for is seven
parts built. The table above is a comparison of seven strings against one, and it says so
in this file only because somebody thought to check.

The same five inputs, with every part read on both sides:

| input | .Gram | Regex | Regex, compiled |
| --- | --: | --: | --: |
| `http://example.com` | 105.6 ns | 757.4 ns (7.25×) | 445.1 ns (4.26×) |
| `https://192.168.0.1/` | 106.8 ns | 725.7 ns (6.59×) | 443.9 ns (4.03×) |
| `https://exa mple.com/` — no match | 49.0 ns | 471.9 ns (8.72×) | 121.6 ns (2.25×) |
| a 47-character URL with every part | 286.0 ns | 800.4 ns (2.88×) | 463.5 ns (1.67×) |
| an 84-character path of eight segments | 168.2 ns | 1438.6 ns (8.42×) | 634.4 ns (3.71×) |

**Asking for all seven costs this nothing.** Every row is within 5% of its own row above,
in both directions, and the allocation figures are identical to the byte. They were built
before the call returned; reading them reads fields. It is also the check that says whether
a run is worth reading at all — two measurements that must agree, and a run where they come
out 20% apart is a run something else was happening during.

**It costs the compiled pattern 32% to 52%** on the four inputs that match — 315→445,
304→444, 480→634 and 306→464 ns, and 32 to 208 bytes more each. Only the refusal is
unchanged, because a refusal has no parts to cut.

**The input that is level on the first table is 1.62× ahead on this one.** That is the whole
of what the two tables are for: the question the pattern is built for and the question this
is.

Neither table is the honest one on its own. The first flatters the pattern by asking for
the one thing it defers; the second flatters this by asking for everything it built anyway.
Together they say the deferral is real and worth something to a caller who wants one part,
and is a cost the moment the caller wants the parse.

### Which instrument, and why

`--against` measures the same six methods `UrlBenchmarks` does — through the benchmark class
itself, so the work is the same work — but round-robin: every method once per round, rounds
repeating, all in one process. `DefaultJob` is the better instrument for an absolute number
and cannot be the better one for a ratio, because it runs each case in a process of its own,
one after another: `.Gram` is measured at one minute and `Regex` at another, and a ratio
between them assumes nothing about the machine changed in between.

On an idle machine nothing does, and the two agree. On this one, three `DefaultJob` runs in
a row had to be thrown away — `.Gram` and `.Gram, every part`, which do the same work, came
out 21% and 28% apart, and in the third only three of the five input blocks were usable,
because BenchmarkDotNet runs blocks in sequence and interference is local in time.
`--against` came through the same conditions with every method's own spread between 0.3% and
6%, and two independent runs agreeing to within 0.05 on every ratio.

It also subtracts what the loop and the indirect call cost — 1.5 ns here — for a reason
worth stating: a constant added to both sides of a ratio drags the ratio towards one, so
leaving it in flatters whichever engine is slower.

Use `DefaultJob` for absolute nanoseconds and allocation on a quiet machine. Use `--against`
when what is wanted is the comparison, or when the machine is not quiet.

### Reading these numbers between runs

**Two of these five inputs are too short to compare between runs.** Run the identical
binary twice and `http://example.com` and `https://192.168.0.1/` — both around 140 ns —
move by 9% and 14%. The other three were once described here as holding to within 2%; that
was optimistic. The 47-character URL moved 6.6% (242.5 → 226.6 ns) between the two runs
this file has carried, on parsing code neither run changed. Two per cent is the floor for
the 84-character path and nothing else. A difference smaller than an input's own movement
is not a difference, whatever the compiled pattern beside it did. The one time this was
ignored, a 17% "regression" on the IP-host form survived a stable control
and three repetitions of a second instrument before five repetitions said it had never
been there (`docs/internal/next.md`, "Three measurements said this was a regression").

**Compare the ratios between runs, not the nanoseconds**, and only for the inputs stable
enough to compare at all. Two runs back `Regex, compiled` sat at
365.5/328.2/138.9/332.8/570.6 ns on these inputs — the BCL got no faster in between, the
machine was quieter. Against that control the deferred-`Expected` change moved every
ratio (1.30→1.57, 1.30→1.64, 0.73→0.79, 0.75→0.78, 1.50→1.73), and the prefix-literal
change after it moved the refusal 0.79→0.83 and the long path 1.73→1.78.

**This table used to say uniformly 1.2×–2.6× slower.** That was true once — the numbers
below are what it was measured against — but nobody had re-run the benchmark since enough
of this project's own accumulated optimizations (possessive repetitions, predictive
choices, the parser kept between parses, typed value tables) landed to close most of the
gap. Re-measure before trusting either table; `docs/status.md`, "What has been measured"
carries whichever numbers were most recently refreshed.

The earlier numbers this table used to carry before that — 774 ns for the short URL,
1.84 us for the long path — were measured before those same optimizations landed.
`docs/internal/next.md` keeps what each of those was worth, and `Membership.cs` and `Scanning.cs`
beside this file keep the experiments that were measured and rejected.

### Historical per-rule result

Windows, .NET 10, `--job short`, so these are indicative rather than publishable — ratios
against `.Gram` as the baseline:

| input | .Gram | Regex | Regex, compiled |
| --- | --: | --: | --: |
| `http://example.com` | 190 ns | 601 ns (3.2×) | 262 ns (1.4×) |
| `https://192.168.0.1/` | 137 ns | 527 ns (3.8×) | 254 ns (1.9×) |
| `https://exa mple.com/` — no match | 71 ns | 449 ns (6.3×) | 108 ns (1.5×) |
| a 47-character URL with every part | 238 ns | 548 ns (2.3×) | 261 ns (1.1×) |
| an 84-character path of eight segments | 408 ns | 1144 ns (2.8×) | 446 ns (1.1×) |

Read out of that:

- **Against interpreted `Regex`, 2.3× to 6.3×.** Expected: one side is generated straight-
  line C# and the other is walking a pattern at run time.
- **Against `RegexOptions.Compiled`, between 1.1× and 1.9× — the same order.** Also
  expected, and the honest reading is that the generated parser is competitive with the
  best the BCL does rather than in a different class. What it adds over that is typed
  parts, rules that compose, and a grammar somebody can read.
- **The gap is widest on refusal and on the short inputs**, and narrowest on the long
  path, where both engines spend their time in the same character-class loops.
- **Allocation is at parity** — 608–1144 B against regex's 1032–1240 B. Both materialize
  the parts as strings; neither is free. `Regex` allocates nothing when it fails, and
  `.Gram` allocates 72 B, which is small, real, and not yet explained.

### Worth knowing before reading too much into it

`Compiled` pays a large one-off cost that this does not measure — the regex is built once
in a static field, outside the timed region, which flatters it against a parser that has
no build step at all because the build happened at compile time. A benchmark that included
first-call cost would say something quite different, and neither number is the whole
truth on its own.

## The Documents benchmark

`Documents.cs`: the other everyday shape, and the one most grammars actually are — a
file of records with spacing and comments between every operand, values that are spans
of the input, a collection collected in reading order. The URL grammar cannot see any
of this: it has no trivia, so the seam machinery never runs, and its values were on the
engine before any of the value work landed.

Three inputs of the same four hundred entries tell the costs apart: dense (no seam
finds anything — the commonest call, and the fastest to get wrong), spaced (a seam at
every operand), and commented (line and block comments between records, exercising the
scanner's `IndexOf` path).

### Current result

Measured across the 2026-08 generator series (flat lowering scoped per machine, capture
hoisting, valued-flat and sited calls, scanner front tests and delimiter search, CFG
threading), against the state before it:

| | before | after |
|---|---:|---:|
| dense | 287.5 us | 18.9 us |
| spaced | 279.8 us | 19.7 us |
| commented | 276.9 us | 19.9 us |
| allocated per parse | 3.14 MB | 46 KB |

Re-measured 2026-08-27, after the analysis work that closed the series; the numbers
above are that run (BenchmarkDotNet, `--filter *Documents*`).

Fifteenfold in time and sixty-eightfold in allocation, and the 46 KB that remain are
the result itself: four hundred `Setting` objects and their strings. The before-column
allocation is what the review that started the series predicted — the arena wrote per
character, and the value tables grew with it.

The seam costs what it should: spaced runs within a few percent of dense, comments a
few more. The grammar writes its list the natural way — `entries: Entry*` — and §4.5
spaces it, because a repetition of a valued rule is a collection and collections are
separated the way operands are. A valueless repetition (`['0'..'9']+`, `Letter+`) stays
a lexeme; that line has its own semantic tests.

## What a parse costs before it reads anything

Every other comparison here times an input worth parsing, which answers what the engine
costs per character and hides what it costs per call. On `TransactSql.gram` that hardly
matters — the statement is long and the fixed part is lost in it. On a small grammar it is
the question: a parser called once per line of a log pays whatever is fixed on every line.

### A warm call, twice per grammar

`--filter *PreparationBenchmarks*`. `least` is the shortest input the grammar's own rules
accept; `real` is something somebody would hand it.

| grammar | shape | least | real | fixed share | least alloc |
| --- | --- | --: | --: | --: | --: |
| Levels | characters | 39.9 ns | 4,347.5 ns | 0.9% | 24 B |
| Config | trivia | 107.1 ns | 30,149.0 ns | 0.4% | 112 B |
| Url | characters | 99.1 ns | 199.6 ns | **50%** | 240 B |
| Sql-92 | kinds | 197.5 ns | 1,275.7 ns | 16% | 168 B |
| TransactSql | kinds | 1,394.7 ns | 14,123.7 ns | 10% | 928 B |

**Half of a real URL parse is the cost of making the call.** `least` is not zero-length —
`http://a` is eight characters against the real input's forty-seven — so the fixed part is
somewhat under half rather than exactly half, but the shape of the answer does not change:
this is a grammar whose whole job is short inputs, and a benchmark reporting 200 ns has
been reporting two things.

**Over kinds the floor is ten times higher.** `SELECT 1` costs 1.4 µs where `http://a`
costs 99 ns, and the reason is structural rather than a defect: a reading over kinds cuts
the input into tokens before the first rule runs, and on the shortest input that cut is
most of what happens. It is invisible in the SQL numbers everywhere else here because a
statement is long.

`Config` is the control: seven rules over four characters and over four hundred entries,
nothing but the input changed, and the fixed part is four tenths of one per cent.

### The first call of all

`--prepare [name]`. One call each, in the order printed, with nothing having touched that
grammar before — its statics built, its methods jitted at tier zero. No loop and no median,
because warming is the thing being measured, which is also why BenchmarkDotNet cannot ask
this and why the harness is eleven lines of `Stopwatch`.

| grammar | rules | first call | warm | ratio |
| --- | --: | --: | --: | --: |
| Levels | 4 | 7.9 ms | 39.9 ns | — |
| Url | 14 | 3.3 ms | 99.1 ns | 33,000× |
| Config | 9 | 2.1 ms | 107.1 ns | 20,000× |
| Sql-92 | ~130 | 9.6 ms | 197.5 ns | 49,000× |
| TransactSql | ~640 | 44.1 ms | 1,394.7 ns | 32,000× |

**The first row is not comparable**: whichever grammar goes first pays for runtime warm-up
the rest do not. Run `--prepare Url` and Url reads 3.2 ms while Levels, now second, reads
1.8 ms rather than 7.9. Read the rest.

**Forty-four milliseconds for the first T-SQL statement**, against fourteen microseconds
for the next one. For anything that parses a handful of documents and exits — a
command-line tool, a source generator, an editor extension opening a file — that is
essentially the whole bill, and none of the other instruments here can see it. It is the
first thing to look at in the generator, which is measured next.

## What a parse allocates

`--alloc` (`Allocation.cs`) asks the runtime what the thread allocated between two points
and divides by how many parses happened in between — exact, where `MemoryDiagnoser` gives
a rounded per-operation figure. 2026-08-25, before and after the deferred-`Expected`
change (`docs/internal/next.md`):

| parse | before | after |
| --- | --: | --: |
| url, whole value | 400 B | 264 B |
| url, every part | 480 B | 352 B |
| url, host and path | 424 B | 392 B |
| url, no match | 440 B | 88 B |
| forty letters, one string | 168 B | 104 B |
| a hundred letters, one string | 288 B | 224 B |
| forty letters, kept as a span | 0 B | 0 B |
| twenty numbers, each a struct value | 2016 B | 784 B |

**A rejected URL was never free.** This file and `docs/status.md` both used to say it
allocated nothing; it allocated 440 B, and the furthest-failure set was what it spent them
on. Two changes took that to 88: not rebuilding the set on every step back, and then not
wording the message until somebody asks for it (`docs/internal/next.md`, "a refusal says nothing
until it is asked"). What is left is the list that accumulates tied terminals during the
parse itself, which nothing can defer.

What is genuinely zero is a recognition whose value is its own extent — the two
`kept as a span` rows, where nothing is stored because the entry the rule completed into
already holds where it began and where it reached.

## What a rule boundary costs

`CallCost.cs` isolates the two things "one automaton instead of methods" (`docs/internal/next.md`) could
plausibly cost — going through the arena, and not reusing the parser — measured separately
so neither is blamed for the other's share. `--job short`, 2026-08-24, first numbers this
file has carried:

| | mean | allocated |
| --- | --: | --: |
| compiled in place, no arena | 568.5 ns | 168 B |
| called as an arena rule, default pooling | 711.2 ns | 168 B |
| called, an explicit one-slot pool | 698.3 ns | 168 B |
| called, a fresh `Parser` every call | 1276.8 ns | 11064 B |

**Going through the arena instead of being compiled in place costs about 25%** (568 ns
against 711 ns), with the parser pooled either way and allocation identical — this is the
one piece of "one automaton" overhead that shows up on every call regardless of allocation,
and the reason a silent, arena-free subtree of an otherwise arena-using grammar is worth
pulling out into its own method rather than leaving as a state in the shared one.

**The parser is pooled by default, without the consumer doing anything.** `Called as an
arena rule` uses no `RentParser`/`ReturnParser` override at all — the generated code's own
fallback (`Recycled()`, a thread-static one-slot cache) is what ran, and it already lands
within 2% of an explicit consumer-supplied pool. What actually costs — 2.25× the time and
66× the allocation — is a consumer explicitly forcing a fresh `Parser` per call
(`Called_without_pooling`), which nothing does by default and no reasonable consumer would
opt into. "Heavy initialization" is not a default-path problem; it is what happens if
pooling is deliberately turned off.

**2026-09-03.** These grammars are read by methods now, and a file rendered that way has
no `Parser` to pool, so the two pooling rows are gone from `CallCost.cs`. The table above
is what the engine cost when the engine was what ran; the three rows that remain — in
place, called, called and valued — ask the same question of the methods.

## What captures cost

`MaterializationCost.cs` asks a narrower question than the URL benchmark above: on the
input that materializes the most values (the 47-character URL with every part), how much
of the time is recognition and how much is capturing and building the typed result? Three
copies of one grammar, same character tests throughout — `WithCaptures` keeps seven named
parts as strings, `SpanCaptures` keeps the same seven as extents with no string built,
`NoCaptures` captures nothing at all. `DefaultJob`, 2026-08-25, before and after the
single-walk materializer (`docs/internal/next.md`):

| | before | after | allocated |
| --- | --: | --: | --: |
| captured as strings, 7 members | 306.1 ns | 219.2 ns | 328 B |
| captured as spans, no strings built | 279.8 ns | 239.3 ns | 88 B |
| nothing captured | 96.1 ns | 90.8 ns | 0 B |

**Capturing costs a multiple of recognizing the same shape**, and the third row is the
control that says so: 90.8 ns to recognize this URL against 219.2 to recognize it and keep
seven parts. Read it as a ratio rather than a subtraction, since the control moved too:
the seven parts cost **2.19× recognition before this work and 1.41× after**, over the three
changes `docs/internal/next.md` records under materialization.

Note what this grammar does *not* show. Making the materializer a method of its own was
worth 7% on `benchmarks/DotGram.Benchmarks/Urls.cs` and nothing measurable here — the recognizer this
grammar compiles to is 3,772 lines of generated C# against the URL one's 21,500, and that
saving is in how large the method was. A benchmark small enough to be readable is
sometimes small enough to miss what it is measuring.

`HotLoop.cs` is the other instrument, and for changes to materialization it is the one to
read: `--hot 5 everypart` runs the real URL grammar on the input that keeps the most, and
the three materialization changes together took it from 13.44M parses in five seconds to
17.97M. Medians of five, each measured against its own immediate predecessor rather than
against a number from earlier in the day — `docs/internal/next.md` has what believing the second
kind cost.

**The span row does not isolate what strings cost, though it was written to.** After the
walk stopped dominating, it came out *slower* than the strings it was meant to be cheaper
than — declaring seven rules `: @SourceSpan` gives each a value, a rule with a value gets
a boundary, and that grammar pays for seven rule frames the string one does not. Read the
two capture rows as two grammars, not as one grammar with and without strings.

## T-SQL against ScriptDom

`--kinds` asks the two parsers what they read; this asks how long they take about it, over
Microsoft's own corpus of eleven hundred `.sql` files. There are two harnesses because
there are two questions.

### The stand's rows, 2026-09-18 (default tiered PGO)

The stand times five statements of different shapes (`tsql/*`, `StandTsql.cs`) against ScriptDom
in the same process, the tree of one statement each, median of five runs: the generated parser
takes **0.28-0.55x** of ScriptDom's time (1.8-3.6x faster), 0.42-0.67x with positions
(`located`, the one to hold against it), and allocates **2.4-13.2 KB a statement against 48.5-138
KB**. Under `DOTNET_TieredPGO=0` ScriptDom is 60-85% slower and the generated parser 8-20%, so
the ratio widens to 0.21-0.32x; every figure here is with the default. The rows, the spreads
and the twin are in [docs/internal/design/stand-2026-09-18b.md](../docs/internal/design/stand-2026-09-18b.md).

The corpus-wide measurements, both taken on 2026-09-18 at 23:25 on a quiet machine, on logical
processors 0-15 at high priority on the Windows machine of the time, with the runtime's defaults, on main at `68c60c58` (the silent
reading of a refusal, the lookahead fix, the SQL:2023 split and the rest of the week in):

### The number to quote

`ScriptDomBenchmarks` is BenchmarkDotNet: one case per process, warmed and iterated until
the distribution settles, confidence intervals printed beside it.

```console
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --filter '*ScriptDomBenchmarks*'
```

```text
| Method  | Mean      | Error    | StdDev    | Median    | Ratio | RatioSD | Gen0      | Gen1     | Allocated |
|-------- |----------:|---------:|----------:|----------:|------:|--------:|----------:|---------:|----------:|
| Tokens  |  66.48 ms | 1.272 ms |  2.683 ms |  65.34 ms |  0.50 |    0.10 | 6000.0000 | 500.0000 | 288.97 MB |
| Tree    | 137.81 ms | 8.452 ms | 24.922 ms | 148.47 ms |  1.04 |    0.27 | 6000.0000 |        - | 312.83 MB |
| Located |  31.25 ms | 0.498 ms |  0.573 ms |  31.04 ms |  0.23 |    0.05 |  187.5000 |        - |   9.08 MB |
| Grammar |  26.21 ms | 0.508 ms |  0.679 ms |  26.09 ms |  0.20 |    0.04 |  187.5000 |        - |   9.08 MB |
```

One operation is the whole corpus — 7,716 statements, the ones both parsers read, out of
the 8,397 ScriptDom finds (6,861 the last time this was taken: the grammar reads more of the
corpus now). Per statement that is 17.9 µs for ScriptDom's tree, 8.6 µs for its lexer alone,
4.1 µs here with positions and 3.4 µs without.

**Both build a tree of the whole statement.** That has to be said because it was not true
until recently, and because saying it is cheap: what makes it true is the section below —
every one of these statements, printed back out from the tree and handed to ScriptDom,
comes back as the statement it was read from. Hints, options, output clauses, the words a
catalogue statement was given: all kept.

**So the row to hold against ScriptDom's tree is `Located`**, which carries where each part
of the statement was, as ScriptDom always does. That is **4.4 times** (`Grammar`, without
positions, 5.3), and the difference between the two is about a sixth, for nothing in
allocation, since a span is two numbers written into a record that exists either way.

**And 34 times less garbage** — 42.5 KB a statement against 1.2 KB — which is where ScriptDom's
spread comes from: six thousand Gen0 collections per thousand operations against a hundred and
eighty-seven, and `Tree` is the only row here whose standard deviation is in double figures (18%
of its mean, its median 148 ms above its mean of 138) while `Located` beside it holds to under two
per cent.

### The number for the day

`--speed [path] [version] [rounds]` (`Speed.cs`) measures the same four round-robin: every
method once per round, adjacent in time and in one process, and the rounds repeat. What
the machine does to one measurement it does to the four beside it, so the ratio survives a
machine that is not idle — which a developer's machine is not, and which is why this is the
one to run while working. It is for movement, not for a number to quote: the two runs of 31
rounds taken beside the table above spread 25-40% on the lexer and the located reading and
144-168% on `.Gram`, whose rounds fall into a cheap and an expensive kind.

```console
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --speed 170 31
```

```text
against ScriptDom, TSql170Parser, 31 rounds

  7716 of 8397 statements — the ones both parsers read, which is what may be timed
  770 KB of T-SQL a round

                        per statement     MB/s   ratio   spread    allocated
  --------------------------------------------------------------------------
  ScriptDom, tokens          15684 ns      6.2    1.41   36.9%     39251 B
  ScriptDom, tree            22091 ns      4.4    1.00    9.5%     42477 B
  .Gram, located             15681 ns      6.2    1.41   38.8%      1237 B
  .Gram                       9852 ns      9.9    2.24  144.1%      1235 B
```

### The two disagree, and the reason is worth knowing

1.4 against 4.4 is not rounding. **Running everything in one process, which is what makes
the round-robin fair to machine noise, makes it unfair to the parser that allocates less.**
ScriptDom leaves 40 KB a statement on a heap this grammar shares; those collections happen
whenever the runtime decides, which is to say during the rows that did not cause them. Each
BenchmarkDotNet case has a process of its own and pays for its own garbage.

So: `--speed` for whether today's change made something slower, where both sides are
measured under the same conditions and only the movement matters. `ScriptDomBenchmarks` on
a quiet machine for what the two parsers actually cost.

### What is not measured here

ScriptDom's parsers are twelve, one per version, and this is one grammar; the version chain
is not written yet. Both harnesses read each corpus file with the parser its `Baselines<n>`
directory names, so a statement whose syntax was taken out of the language is timed by a
parser that still has it rather than by one recovering from an error — but the grammar
being timed against all twelve is still one grammar and not a version of anything.

## Whether the tree says what the text said

`--roundtrip [path] [version]` (`RoundTrip.cs`) asks the question a refusal count cannot:
the parser read the statement and answered yes — did it build the right thing?

Nothing in this repository could answer that on its own, because the only thing that knows
what the tree should hold is the tree. So ScriptDom is asked, twice, and its own generator
is used as the normal form on both sides:

1. ScriptDom parses the original and prints it — **A**;
2. this grammar parses the original, `SqlWriter` prints it, ScriptDom parses *that* and
   prints it — **B**.

Keyword casing, line breaks, redundant brackets, `INNER` written or left out, every other
way of writing the same statement — all of it is erased before the comparison, because both
sides come out of the same printer. What survives a difference between A and B is a
difference in meaning.

```console
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --roundtrip 180
```

```text
  7716 statements read by both, printed back and put to ScriptDom again

    7716  the same statement            100.0%
       0  read, printed, and different     0.0%
       0  printed into something ScriptDom will not read     0.0%

  kind                                            count    same    share

  and 304 kinds that come back whole
```

The table is empty because every kind comes back whole, which is what the run above says and
not what it said when this section was written: the same run reported 6,830 read and 23.3% the
same, and the rows it printed were the work list that closed it. The 723 statements ScriptDom
reads and this grammar refuses are not in the 7,716 and are `--kinds`' business, not this one's.

**The cutting, the reading and the comparing are `CorpusRoundTrip.cs`**, which
`tests/DotGram.Tests.Slow` compiles as well (`CorpusRoundTripTests`): this switch prints what it
counts, and the suite holds the same counts, per file, to `CorpusBaseline.txt`. So a fall in what
the corpus reads or writes back fails a test rather than waiting for somebody to run this by
hand. One implementation, and what that costs is said where it matters — the gate catches a
*change* in these numbers, not a fault in the cutting or the comparing, which both roads share;
one small assertion in the suite round-trips three statements without going through it.

**The number is completeness, not correctness alone.** Everything the tree reads and drops —
`TOP`, `OVER`, the hints, `OUTPUT`, a named query's `WITH`, the option lists of the DDL —
cannot be printed back, so it lands here as a difference. That is what makes the table
useful: each row measures how much the tree throws away for one kind of statement, ordered by
how often the corpus needs it, and the table is the work list for making the tree lossless
again.

The third row is the sharpest one. A statement that prints into something ScriptDom will not
read is a tree that has lost something *structural* rather than decorative — an `ALTER TABLE`
that kept the word and not the thing it was done to, a `CREATE STATISTICS` with no columns.
Those are nodes to add, not fields.

## What the standard reads

`--standard production file` (`Standard.cs`) puts each line of a file to the BNF of ISO/IEC
9075-2:2023 — `src/DotGram.Sql/Standard/Specification/ISO_IEC_9075-2(E)_Foundation.bnf.txt`,
read as ISO publishes it (`Bnf.cs`) — and prints whether the line is the production named, how
many tokens it is, and the token the reading could not go past. The standard has no engine to
ask, so this is its authority, as `--engine` is T-SQL's: an Earley recognizer
(`StandardOracle.cs`) that cuts the text into the standard's own tokens and recognizes them
against its productions, with the one Syntax Rule it cannot do without — a regular identifier
is no reserved word — written in by hand.

```
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --standard "direct SQL statement" lines.sql
```

A line that begins `--` is skipped. `--standard ? file` says which lexical productions derive
each word of a line, and `--standard ! production` which pieces of the BNF read as empty and
which productions the one named reaches that derive nothing.

Where the grammar publishes a rule of the production's name — `<identifier chain>` as
`TryParseIdentifierChain`, asked of `SqlStandardProductions` (`tests/DotGram.Sql.Productions`), the
test fixture that includes the grammar and publishes its productions, since the shipped class
publishes six levels only — each line is put to it as well, the two verdicts are printed side by
side with `≠` where they differ, and the count of both closes the run. That is how the grammar is
held to the standard: a row goes into `SqlStandardParserTests` once the two agree on it. A line's
milliseconds are mostly the recognizer's; the grammar's own time, and its slowest line, are said
after the count, timed on a second reading of each line so that compiling the parser is not counted.
`--standard =production file` leaves the recognizer out and prints the grammar's verdict and time
alone, line by line — what to use when looking for a line the grammar is slow on.

`--bnf-gram [file]` (`BnfGram.cs`) writes the same BNF as a `.gram` skeleton — every production
under a rule named after it, the lexical ones in a namespace of their own — by default to
`.work/SqlStandard.skeleton.gram`, for the standard's grammar to be written from by hand.

## How an alternative that begins like its siblings is written

`AlternativeShape.cs`. Over kinds a choice is usually decided by the first token, and then
nothing is tried in order at all. What is left is the minority the normalizer factors:
alternatives that begin alike, whose shared head is read — and, if it is captured,
captured — before the choice. Each of them then has to be able to say "not me, try the
next" from halfway through, and there are three ways to write that without a jump: a
method of its own that says it by returning a number, a local function that says the same
and reaches the head by capturing it, or a staircase of nested `if`s written in place,
where saying it is falling off the end of the staircase.

Three alternatives of twelve tokens, two of which run to their last token and fail there,
over a head of two or ten captured positions. `--filter *AlternativeShape*`, 2026-09-03:

| | head of 2 | head of 10 |
| --- | --: | --: |
| a method of its own | 20.09 us | 28.11 us |
| a local function | 20.07 us | 28.07 us |
| written in place, a staircase | 24.95 us | 33.80 us |
| a method the JIT may not compile in | 33.02 us | 44.33 us |

**Writing it in place is the slowest of the three that anyone would write**, by 20–24%,
and it is slower at both head widths. That is the opposite of what "a call costs
something" suggests, and the last row says why: the call costs nothing because the JIT
compiles the part into its caller, and a part it is forbidden to compile in costs 58–64%.
So the question is not whether to extract but whether what is extracted stays small
enough to be put back — which is the same fact `Machine.Sizes.cs` was built around,
arriving from the other end.

**How wide the shared head is turns out not to be the axis.** Ten captured positions cost
more than two, but they cost the same more in all three shapes, so passing them as
arguments is not what it costs. That is the thing this was built to find out, because it
is the one argument against extracting: the parameters. There is no case against them.

**A local function is not a third option.** Roslyn compiles it to an ordinary static
method taking a struct closure by reference — it is the first shape with every captured
local passed by reference rather than the read-only ones by value, and it cannot capture
the input at all, because a `ReadOnlySpan` may not go into a closure (CS9108). It measures
the same because it is the same, and it is kept in the table so that nobody has to ask
again.

`AlternativeLength.cs` below measures the boundary this does not: how long the alternative
may be before the JIT stops compiling it in.

## How long an alternative may be before a method of its own stops being free

The table above leaves one thing open, and it is the thing that could have made extracting
wrong. A method costs nothing while the JIT compiles it into its caller, and 58-64% where
it may not. So: how long may the alternative be before it stops? Above that length the
reader would be paying, and nothing would say so.

The same alternative at five lengths, each as an ordinary method and as one the JIT is
forbidden to compile in. While the two differ, the ordinary one is being compiled in.
`--filter *AlternativeLength*`, 2026-09-03:

| tokens in the alternative | a method of its own | one that may not be compiled in | ratio |
| --: | --: | --: | --: |
| 4 | 6.78 us | 15.81 us | 2.33 |
| 8 | 10.24 us | 19.52 us | 1.91 |
| 16 | 18.35 us | 26.72 us | 1.46 |
| 32 | 37.44 us | 44.11 us | 1.18 |
| 64 | 90.72 us | 90.74 us | 1.00 |

**The line is between 32 and 64 tokens**, and at 64 the two are the same to within a
fiftieth of a percent — the JIT has stopped, and there is nothing left to lose.

**And the penalty for being past it is nothing, because it arrives already spent.** The
call costs a constant — about 1 ns, the same at every length — while the alternative's own
work grows with it. So the 58-64% of the first table is what a *short* alternative would
pay if it were not compiled in, and a short alternative always is. By the time the JIT
gives up, the call it will not remove has become a rounding error.

Which closes the question the first table opened, and closes it by saying there is nothing
to guard. There is no length at which writing the alternative in place becomes the better
choice: below the line the call is free, above it the call is negligible, and the staircase
is 20-24% worse throughout. The emitter needs no size check here, and this is the reason it
has none.

For scale: the longest alternative in the SQL grammar is around a dozen elements, so a real
grammar is not near this at all.

One thing neither table measures: a working set larger than a cache. Everything here is 48
KB of tokens read through a log that wraps, so what is being compared is register
allocation and branch layout. On a megabyte of input, a shape that is three times the code
for the same reading may pay for it in the instruction cache, and that is a different
question — `--big` is where it would be asked, once the reader can write the SQL parser.

## A settlement feed, whole against a part at a time

`WideFeedBenchmarks.cs`. Forty-seven fields a record, converted as they are read — `long`,
`int`, `decimal`, `DateOnly`, `DateTime`, an enum and a good deal of text — so what is
measured is the whole job and not a recognizer handing back substrings for somebody else to
parse. Three doors: the whole file as one string, a `TextReader`, and `File.ReadLines`.
`--filter *WideFeed* --job short`, 2026-09-03:

| records | | mean | allocated |
| --: | --- | --: | --: |
| 100,000 | string | 265.1 ms | 592.76 MB |
| | TextReader | 183.2 ms | 109.19 MB |
| | File.ReadLines | 198.4 ms | 214.83 MB |
| 1,000,000 | string | 3,161.5 ms | 5376.69 MB |
| | TextReader | 1,878.2 ms | 1105.66 MB |
| | File.ReadLines | 1,970.5 ms | 2174.62 MB |

**Streaming is not the slower door.** It is 0.59-0.69× the time and a fifth of the
allocation, and the allocation is the reason for the time: the whole-string parse collects
in the second generation at both sizes (2,000 and 8,000 gen-2 collections) and the streamed
one never leaves the first. Reading a feed a record at a time is what the window is for,
and here it costs nothing to use — it pays.

**These rows could not be produced until 2026-09-03**, which is the thing worth remembering
about them. Both sizes failed in setup: a scanner that matched threw away how far it had
followed the input, so a record the window cut in half looked like a record that did not
match, and the stream closed a repetition that had not ended after a hundred and fourteen
records of a hundred thousand (docs/internal/next.md, "a scanner that matched threw away how far it
had looked"). Nothing caught it until every benchmark in the repository was run at once.

## What a streamed parse holds

`--feed`, over `StreamingBenchmarks.cs`'s grammar. The input is made a line at a time by
`MadeFeed.cs` and never held, so what is measured is the parse rather than a disk — and so
that a claim about twenty gigabytes does not need twenty gigabytes of disk to check.

Two sizes, because the claim is about the difference between them rather than about either
number. Windows, .NET 10, one process each:

| rows | read | seconds | managed peak | working set |
| --: | --: | --: | --: | --: |
| 40,000,002 | 1.41 GiB | 12.9 s | 37.8 MiB | 83.0 MiB |
| 600,000,002 | 21.17 GiB | 198.1 s | 48.3 MiB | 78.2 MiB |

**Fifteen times the input, and the working set went down.** What a streamed parse holds is
the window and the record in hand, so the file's size is not in the figure: 19.8 GiB more
input left the process 4.8 MiB smaller.

The managed peak is sampled once every million records, so the longer run takes fifteen
times as many samples and finds a higher point in the collection cycle — 48.3 against 37.8
MiB is where the samples landed, not a heap that grew. What says it did not grow is that
the working set, which is not sampled, did not.

The row count is what the parse handed back: one part per line, plus the header and the
trailer. Nothing keeps them — the loop counts and drops, which is what a caller writing to
a database or adding up a column does, and what makes the figure the parser's rather than
the caller's.

## Generated source and compiled code size

After building baseline and candidate parser projects for Release net10.0, run:

```console
dotnet run --project benchmarks/DotGram.CodeSize -c Release -- <before-repository> <after-repository>
```

The tool compares SQL and ExpressionLanguage generated source files, byte counts with
repository paths normalized, line counts, DLL sizes, and method IL instruction bytes.
It separates Located and Immediate variants in the IL totals. Both trees must use the
same grammar revision and build settings; existing files under .build/obj/*/GeneratedFiles must
belong to those builds. It does not build or clean either tree.

Raw source bytes include absolute #line paths, and DLLs may contain embedded debug
information. Use normalized source bytes and IL totals for code-size conclusions.
IL totals include handwritten partial members and nested types; they exclude metadata,
method headers, exception tables and native JIT code. The JSON-lines output can be kept
beside throughput and allocation reports for each optimization.

See [the September 15 comparison](../docs/internal/design/parser-comparison-2026-09-15.md#generated-code-size).
