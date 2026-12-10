# Scratch: recursion idioms (not for main)

- `bench/`: scratch grammars (recursion against loop, bracket recursion against a counter or a stack of kinds, door-9
  shared prefix), hand-written island recognizers (what a Dyck-island template would emit), a hand-written explicit-stack
  reader, and copies of two generated readers with the stack probe removed. Modes: `icount` (user-mode instructions per
  level, slope between sizes 10 and 110, PGO off), `deep` (one reading at size n: time, hand-offs, threads, peak working
  set), `diff` (every text up to a length: verdicts and values), `messages` (positions and messages), `margin` (a list at
  the depth where the first hand-off happens), `door9` (the shared-prefix ladder).
- `lab/`: a census of recursive components (bracket / tail / climb / general, observed or not) and of the shared-prefix
  pairs the GRAM4054 analysis finds over characters, per component class. Built against the generator under an assembly
  name that sees its internals.

Build: `dotnet build -c Release -p:UseSharedCompilation=false -nodeReuse:false` in each, with `Generator` pointing at a
built `DotGram.dll`. Run with `DOTNET_TieredPGO=0`.
