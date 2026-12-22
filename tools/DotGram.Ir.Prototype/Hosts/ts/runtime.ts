// What every printed parser stands on: the input, the tape of decisions, the furthest refusal,
// and the register a function leaves its value in. Hand-written, once for every grammar.

export class Runtime
{
	text = "";
	len = 0;

	host: any = undefined;

	// What the function that last returned built.
	rv: any = undefined;

	// Inside a look: nothing is recorded, and nothing is built.
	quiet = 0;
	unbuilt = 0;

	// The strength a function with binding powers is called at: put here by its call, taken at its entry.
	strength = 0;

	// Which reading the publication being read is: the parts other readings keep fail here.
	reading = 0;

	// The furthest refusal, as the generated C# parser keeps it (Refuse_DotGram and the rest), sets told
	// apart by their number as the C# parser tells its arrays apart by reference: the position; the sets
	// recorded there, once each (what the head line prints); and the sets as said, the first and then
	// each that tied with it in order, a refusal that names nothing first as NOTHING, and the mark of a
	// cut list (TRUNCATED) last where more than TIE_CAP tied.
	refusedAt = -1;
	refused: number[] = [];
	said: number[] = [];

	// One past where the input ran out, as the C# parser marks it (Failure.OutOfInput): a refusal inside a look at
	// the end of the input, and a positive look refused where anything in it ran out, where it began. A refusal at
	// the place after the mark is starved: more input was wanted there.
	outOfInput = 0;

	// The reading that records only how far it got, as a published C# parse reads a refused input first.
	silent = false;

	// Per set, by number: whether it is a guard that said no, and whether it holds a rule's own words
	// (both printed with the parser). How many times each set is among the ties, and how many of the
	// ties hold a rule's own words: what the C# parser's counted list answers without a search.
	guarding: boolean[] = [];
	spoken: boolean[] = [];
	tiedCount = new Int32Array(0);
	worded = 0;

	// The tape: a decision and the last value it can take, an entry. Under the cursor is what an
	// earlier run wrote, read back; past the count a new entry is opened.
	ways = new Int32Array(64);
	count = 0;
	cursor = 0;
	retries = 0;

	// What a parser printed to count writes: functions entered and turns begun, decisions opened
	// or read back, turns gone straight to. A parser printed to be timed never touches them.
	kSteps = 0;
	kEntered = 0;
	kJumps = 0;

	// What a resuming reading keeps: a record a turn begun or a statement ended, behind the
	// sentinel that names the statement's entry on the tape. A record is good while the tape is not
	// cut below its key (the cursor where it was made); the records are a stack in the order of
	// their keys, cut with the tape. Each record names its owner (the sentinel) and the owner's
	// record before it; the head of each owner is kept beside the tape and never cleared - a head
	// left from an earlier owner or an earlier reading is told apart by the owner the record names.
	// Flags: 1 a statement ended (else a turn began), 2 it read, 4 it was made unbuilt.
	kKey = new Int32Array(64);
	kOwner = new Int32Array(64);
	kPrev = new Int32Array(64);
	kPos = new Int32Array(64);
	kTurns = new Int32Array(64);
	kFlags = new Int32Array(64);
	kBase = new Int32Array(64);
	kSerial = new Int32Array(64);
	kShortened = new Int32Array(64);
	kCount = 0;

	// How many times a list was shortened (shorten): a record is stale once a list it holds was
	// shortened below what it held after it was made.
	shortened = 0;

	// The cuts made while any record is kept, those that matter: a later cut to a lower or equal
	// place takes the place of an earlier one, so the places and the serials rise from the bottom.
	// A record is stale once a cut remembered after it (by serial) went to its key or below.
	cutKey = new Int32Array(64);
	cutSerial = new Int32Array(64);
	cutTop = 0;
	serial = 0;

	// Wrong on purpose: a record is taken whatever was cut after it (the test of the cut check).
	noCutCheck = false;

	// What the slots a kept statement writes held: two entries a slot (a value, or a list and its length).
	kv: any[] = [];
	kvTop = 0;

	heads = new Int32Array(64);

	// Wrong on purpose: a head is taken without asking whose it is (the test of the owner check).
	anyOwner = false;

	// What was refused before an attempt that stood was read once more to be built, a loop a level.
	keptRefusals: { at: number; refused: number[]; said: number[] }[] = [];

	// The frames of the functions printed as machines: numbers in one array and values in the
	// other, a frame of each a call, the topmost last. The last number of a frame says whose it
	// is and the first where its owner goes on.
	I = new Int32Array(1024);
	V: any[] = [];
	top = 0;
	valueTop = 0;

	// How many numbers, and how many values, the frames may take before the input is called too
	// deep. The limit is the caller's to set: memory stands behind it, and the longest array the
	// language makes (somewhat over a hundred million values in V8).
	frameLimit = 1 << 26;

	begin(text: string, host: any): void
	{
		this.text = text;
		this.len = text.length;
		this.host = host;
		this.rv = undefined;
		this.quiet = 0;
		this.unbuilt = 0;
		this.refusedAt = -1;
		this.outOfInput = 0;
		this.refused.length = 0;
		this.untieAll();
		this.count = 0;
		this.cursor = 0;
		this.retries = 0;
		this.kSteps = 0;
		this.kEntered = 0;
		this.kJumps = 0;
		this.kCount = 0;
		this.kvTop = 0;
		this.cutTop = 0;
		this.serial = 0;
		this.shortened = 0;
		this.keptRefusals.length = 0;
		this.top = 0;
		this.valueTop = 0;
		this.V.length = 0;
	}

	// A frame for the machine of that number, which begins at its first state.
	call(id: number, numbers: number, values: number): void
	{
		const top = this.top + numbers;

		if (top > this.I.length)
		{
			if (top > this.frameLimit)
				throw new RangeError("The input nests deeper than the frames may.");

			const grown = new Int32Array(Math.max(top, this.I.length * 2));

			grown.set(this.I);
			this.I = grown;
		}

		this.I[top - numbers] = 0;
		this.I[top - 1] = id;
		this.top = top;
		this.valueTop += values;

		if (this.valueTop > this.V.length)
		{
			if (this.valueTop > this.frameLimit)
				throw new RangeError("The input nests deeper than the frames may.");

			while (this.V.length < this.valueTop)
				this.V.push(undefined);
		}
	}

	static readonly UNRECORDED = -1;
	static readonly NOTHING = -2;
	static readonly TRUNCATED = -3;
	static readonly TIE_CAP = 16384;

	// A refusal: furthest, it clears what was said short of it (one that names nothing too); where the
	// reading stands, a set ties unless it is the first or the last tie; a guard's set is said once. A
	// place that records nothing (UNRECORDED) is never printed as a refusal, so never comes here.
	refuse(at: number, expected: number): void
	{
		if (this.silent)
		{
			if (at > this.refusedAt)
				this.refusedAt = at;

			return;
		}

		if (at > this.refusedAt)
		{
			this.refusedAt = at;
			this.refused.length = 0;
			this.untieAll();
			this.said.push(expected);
		}
		else if (expected >= 0 && at === this.refusedAt && this.said[0] !== expected && !(this.said.length > 1 && this.said[this.said.length - 1] === expected))
			this.tie(expected);

		if (at === this.refusedAt && expected >= 0 && !this.refused.includes(expected))
			this.refused.push(expected);
	}

	// A refusal inside a look, at the end of the input: the look it is in ran out, if it is refused.
	ranOut(at: number): void
	{
		if (at + 1 > this.outOfInput)
			this.outOfInput = at + 1;
	}

	// A set that tied (Tie_DotGram): kept while fewer than the cap tied, then the mark of the cut once, then
	// nothing; a guard's only below the cap and once, and at the cap a guard gives its place up.
	tie(expected: number): void
	{
		const ties = this.said.length - 1;

		if (this.guarding[expected])
		{
			if (ties < Runtime.TIE_CAP && this.said[0] !== expected && this.countOf(expected) === 0)
				this.tied(expected);

			return;
		}

		if (ties < Runtime.TIE_CAP)
		{
			this.tied(expected);

			return;
		}

		if (ties > Runtime.TIE_CAP)
			return;

		for (let at = this.said.length - 1; at >= 1; at--)
			if (this.said[at] >= 0 && this.guarding[this.said[at]])
			{
				this.untie(at);
				this.tied(expected);

				return;
			}

		this.tied(Runtime.TRUNCATED);
	}

	countOf(expected: number): number
	{
		return expected < this.tiedCount.length ? this.tiedCount[expected] : 0;
	}

	// The ties' list changed only through these, so that the counts stay its own.
	tied(expected: number): void
	{
		if (expected >= 0)
		{
			if (expected >= this.tiedCount.length)
			{
				const grown = new Int32Array(Math.max(expected + 1, this.tiedCount.length * 2, 16));

				grown.set(this.tiedCount);
				this.tiedCount = grown;
			}

			this.tiedCount[expected]++;

			if (this.spoken[expected])
				this.worded++;
		}

		this.said.push(expected);
	}

	untie(at: number): void
	{
		const expected = this.said[at];

		if (expected >= 0)
		{
			this.tiedCount[expected]--;

			if (this.spoken[expected])
				this.worded--;
		}

		this.said.splice(at, 1);
	}

	untieFrom(from: number): void
	{
		while (this.said.length > from)
			this.untie(this.said.length - 1);
	}

	untieAll(): void
	{
		this.untieFrom(1);
		this.said.length = 0;
	}

	// The said list put back from a copy, counted again.
	resaid(said: number[]): void
	{
		this.untieAll();

		if (said.length > 0)
			this.said.push(said[0]);

		for (let i = 1; i < said.length; i++)
			this.tied(said[i]);
	}

	// What a choice wanted, said over what the call that begins its widest group said at the same place
	// (Refuse_DotGram_Over): what the call said there goes for it — all of it where nothing was recorded
	// there before the call (stood below 0), otherwise the ties after the first that many — unless what is
	// there holds a rule's own words; and the set the call said is dropped for it.
	refuseOver(at: number, expected: number, covered: number, stood: number): void
	{
		if (this.silent)
		{
			this.refuse(at, expected);

			return;
		}

		if (at === this.refusedAt && !(this.said.length > 0 && this.said[0] >= 0 && this.spoken[this.said[0]]) && this.worded === 0)
		{
			if (stood < 0)
			{
				this.untieAll();
				this.said.push(expected);
				this.refused.length = 0;
				this.refused.push(expected);

				return;
			}

			this.untieFrom(1 + stood);
		}

		if (at === this.refusedAt)
		{
			if (this.said.length > 0 && this.said[0] === covered)
				this.said[0] = expected;

			const tied = this.countOf(covered) > 0 ? this.said.indexOf(covered, 1) : -1;

			if (tied > 0)
				this.untie(tied);

			this.refused.length = 0;

			for (const one of this.said)
				if (one >= 0 && !this.refused.includes(one))
					this.refused.push(one);
		}

		this.refuse(at, expected);
	}

	// How many sets tied after the first where the reading stands, before a call: -1 where nothing is recorded there yet.
	stoodAt(p: number): number
	{
		return this.refusedAt < p ? -1 : this.said.length - 1;
	}

	// The name of a rule that reads one lexeme, said where a call of it refused having read nothing, over what the call
	// said there (Refuse_DotGram_Named): all of it where nothing was named there before the call (stood below 0), otherwise
	// the ties after the first that many — unless what is there holds a rule's own words. Where the call named nothing
	// there, nothing is said for it either; quiet, nothing at all.
	refuseNamed(at: number, expected: number, stood: number): void
	{
		if (this.silent || at !== this.refusedAt)
			return;

		// Only what the call recorded: words recorded before it stay, and are the whole answer still.
		for (let i = stood < 0 ? 0 : 1 + stood; i < this.said.length; i++)
			if (this.said[i] >= 0 && this.spoken[this.said[i]])
				return;

		if (stood < 0)
		{
			if (this.namesNothing())
				return;

			this.untieAll();
			this.said.push(expected);
			this.refused.length = 0;
			this.refused.push(expected);

			return;
		}

		if (this.said.length - 1 <= stood)
			return;

		this.untieFrom(1 + stood);
		this.refused.length = 0;

		for (const one of this.said)
			if (one >= 0 && !this.refused.includes(one))
				this.refused.push(one);

		this.refuse(at, expected);
	}

	// How many sets tied where the furthest refusal stands, before a call of a rule the engine scans first: -1 where
	// what stands there names nothing (Refuse_DotGram_Gave).
	gaveTied(): number
	{
		return this.said.length === 0 || this.said[0] < 0 ? -1 : this.said.length - 1;
	}

	// What such a call recorded, given back where it matched (Refuse_DotGram_Gave): where the furthest refusal moved on,
	// it goes back to where it stood with nothing named there; where it stood still, the later ties are taken back.
	gave(at: number, outOfInput: number, tied: number): void
	{
		this.outOfInput = outOfInput;

		if (this.refusedAt !== at || tied < 0)
		{
			this.refusedAt = at;
			this.refused.length = 0;
			this.untieAll();

			return;
		}

		if (this.said.length - 1 <= tied)
			return;

		this.untieFrom(1 + tied);
		this.refused.length = 0;

		for (const one of this.said)
			if (one >= 0 && !this.refused.includes(one))
				this.refused.push(one);
	}

	// How many sets tied after the first where the reading stands, before a call of a lexeme: -1 where nothing is
	// recorded there yet, or what is recorded there names nothing.
	namedAt(p: number): number
	{
		return this.refusedAt < p || this.namesNothing() ? -1 : this.said.length - 1;
	}

	// Whether what is recorded where the reading stands furthest names nothing: no set, or one that names nothing, alone.
	namesNothing(): boolean
	{
		return this.said.length === 0 || this.said.length === 1 && this.said[0] < 0;
	}

	// How far the input agrees with a run of literals at a place: the most any of them agrees with it.
	runAgreed(at: number, texts: string[]): number
	{
		let most = 0;

		for (const text of texts)
		{
			const agreed = this.agree(at, text);

			if (agreed > most)
				most = agreed;
		}

		return most;
	}

	enter(last: number): number
	{
		if (this.cursor < this.count)
			return this.cursor++;

		if (this.count * 2 + 2 > this.ways.length)
			this.grow();

		this.ways[this.count * 2] = 0;
		this.ways[this.count * 2 + 1] = last;
		this.count++;
		this.cursor = this.count;

		return this.count - 1;
	}

	// What a parser printed to measure the least cost of its kept statements calls where the tape
	// is read back: nothing in it but a count, so that the entry is one compare.
	slow(): void
	{
		this.kJumps++;
	}

	// A sentinel opened where the tape is read for the first time: a decision that can never move.
	sentinel(): number
	{
		const at = this.count;

		if (at * 2 + 2 > this.ways.length)
			this.grow();

		this.ways[at * 2] = 0;
		this.ways[at * 2 + 1] = 0;
		this.count = at + 1;
		this.cursor = at + 1;

		return at;
	}

	// Off the paths that open decisions, so that they stay small.
	grow(): void
	{
		const grown = new Int32Array(this.ways.length * 2);

		grown.set(this.ways);
		this.ways = grown;

		const heads = new Int32Array(this.ways.length);

		heads.set(this.heads);
		this.heads = heads;
	}

	enterCounted(last: number): number
	{
		this.kEntered++;

		return this.enter(last);
	}

	next(way: number, value: number): void
	{
		this.ways[way * 2] = value;
		this.count = way + 1;
		this.cursor = way + 1;

		if (this.kCount > 0)
			this.cut();
	}

	// The tape was cut: what was kept of places no longer behind it goes.
	cut(): void
	{
		while (this.kCount > 0 && this.kKey[this.kCount - 1] >= this.count)
		{
			const i = --this.kCount;

			this.heads[this.kOwner[i]] = this.kPrev[i];
			this.kvTop = this.kBase[i];
		}

		// A record below the top may be stale by this cut: the cut is remembered while any is kept.
		if (this.kCount === 0)
		{
			this.cutTop = 0;

			return;
		}

		while (this.cutTop > 0 && this.cutKey[this.cutTop - 1] >= this.count)
			this.cutTop--;

		if (this.cutTop === this.cutKey.length)
		{
			const keys = new Int32Array(this.cutTop * 2);
			const serials = new Int32Array(this.cutTop * 2);

			keys.set(this.cutKey);
			serials.set(this.cutSerial);
			this.cutKey = keys;
			this.cutSerial = serials;
		}

		this.cutKey[this.cutTop] = this.count;
		this.cutSerial[this.cutTop] = ++this.serial;
		this.cutTop++;
	}

	// Whether a cut remembered after the serial went to the key or below.
	cutAfter(serial: number, key: number): boolean
	{
		const top = this.cutTop - 1;

		if (top < 0 || this.cutSerial[top] <= serial)
			return false;

		if (this.cutKey[top] <= key)
			return true;

		let low = 0;
		let high = top;

		while (low < high)
		{
			const middle = (low + high) >> 1;

			if (this.cutSerial[middle] > serial)
				high = middle;
			else
				low = middle + 1;
		}

		return this.cutKey[low] <= key;
	}

	// The latest good record of a sentinel's entry, or -1: a head left from an earlier entry or
	// reading names another owner; stale records on the way are passed over and the head moves on.
	head(sentinel: number): number
	{
		let h = this.heads[sentinel];

		while (h >= 0 && h < this.kCount && (this.anyOwner || this.kOwner[h] === sentinel))
		{
			if (this.noCutCheck || this.kKey[h] < this.count && !this.cutAfter(this.kSerial[h], this.kKey[h]) &&
				(this.kShortened[h] === this.shortened || this.listsHold(h)))
			{
				this.heads[sentinel] = h;

				return h;
			}

			h = this.kPrev[h];
		}

		return -1;
	}

	// A list put back to a length it held: shortened where it holds more, and the shortening
	// remembered on the list as the tape's cuts are (lengths and serials rise from the bottom).
	shorten(list: any[], length: number): void
	{
		if (list.length <= length)
			return;

		list.length = length;

		const cuts: [number, number][] = ((list as any).cuts ??= []);

		while (cuts.length > 0 && cuts[cuts.length - 1][0] >= length)
			cuts.pop();

		cuts.push([length, ++this.shortened]);
	}

	// Whether every list a record holds still holds, at its front, what it held when it was made.
	listsHold(h: number): boolean
	{
		const end = h + 1 < this.kCount ? this.kBase[h + 1] : this.kvTop;
		const made = this.kShortened[h];

		for (let i = this.kBase[h]; i < end; i += 2)
		{
			const cuts: [number, number][] | undefined = Array.isArray(this.kv[i]) ? (this.kv[i] as any).cuts : undefined;

			if (cuts === undefined || cuts.length === 0 || cuts[cuts.length - 1][1] <= made)
				continue;

			// The shortest it was cut to since the record is the first cut remembered after it.
			let low = 0, high = cuts.length - 1;

			while (low < high)
			{
				const middle = (low + high) >> 1;

				if (cuts[middle][1] > made)
					high = middle;
				else
					low = middle + 1;
			}

			if (cuts[low][0] < this.kv[i + 1])
				return false;
		}

		return true;
	}

	// Whether a record can stand for what the reading would do: one made while building, always;
	// one made unbuilt, only in a reading that builds nothing.
	usable(h: number): boolean
	{
		return (this.kFlags[h] & 4) === 0 || this.unbuilt > 0;
	}

	// A record of where a turn began (end false) or a statement ended, at the cursor, where one is
	// wanted: none of the owner yet, a later turn than its last, or one made unbuilt where this
	// reading builds. The index, whose n slots the caller fills, or -1.
	keep(owner: number, end: boolean, p: number, turns: number, read: boolean, n: number): number
	{
		const key = this.cursor;
		const h = this.head(owner);

		if (h >= 0 && !(end ? (this.kFlags[h] & 1) === 0 : (this.kFlags[h] & 1) === 0 && this.kTurns[h] < turns) && this.usable(h))
			return -1;

		if (this.kCount === this.kKey.length)
		{
			const size = this.kCount * 2;

			for (const name of ["kKey", "kOwner", "kPrev", "kPos", "kTurns", "kFlags", "kBase", "kSerial", "kShortened"] as const)
			{
				const grown = new Int32Array(size);

				grown.set(this[name]);
				this[name] = grown;
			}
		}

		const i = this.kCount++;

		this.kKey[i] = key;
		this.kOwner[i] = owner;
		this.kPrev[i] = h;
		this.kPos[i] = p;
		this.kTurns[i] = turns;
		this.kFlags[i] = (end ? 1 : 0) | (read ? 2 : 0) | (this.unbuilt > 0 ? 4 : 0);
		this.kBase[i] = this.kvTop;
		this.kSerial[i] = this.serial;
		this.kShortened[i] = this.shortened;
		this.kvTop += n * 2;

		while (this.kv.length < this.kvTop)
			this.kv.push(undefined);

		this.heads[owner] = i;

		return i;
	}

	// What the tape and the records hold on to, in bytes, as allocated.
	held(): number
	{
		return this.ways.length * 4 + this.heads.length * 4 + this.kKey.length * 4 * 7 + this.kv.length * 8;
	}

	// After a reading: storage grown past the bound (in entries of the tape) goes back to its first
	// size, so that one long refusal does not keep its arrays for every reading after it.
	release(bound: number): void
	{
		if (this.ways.length > bound * 2)
		{
			this.ways = new Int32Array(64);
			this.heads = new Int32Array(64);
		}

		if (this.kKey.length > bound)
		{
			for (const name of ["kKey", "kOwner", "kPrev", "kPos", "kTurns", "kFlags", "kBase", "kSerial", "kShortened"] as const)
				this[name] = new Int32Array(64);
		}

		if (this.kv.length > bound * 2)
			this.kv = [];
	}

	// A way given back: the first is read building still; the second, where the reading was building, stops building.
	retried(u: number): number
	{
		if (u === 1)
		{
			this.unbuilt = 1;

			return 2;
		}

		return u === 0 && this.unbuilt === 0 ? 1 : u;
	}

	// An attempt stood after the loop stopped building: it is read once more, built, from the
	// loop's start (3); or that reading stood, and what it said of a refusal is taken back (0).
	stood(u: number, segment: number): number
	{
		if (u === 2)
		{
			this.keptRefusals.push({ at: this.refusedAt, refused: this.refused.slice(), said: this.said.slice() });
			this.unbuilt = 0;
			this.cursor = segment;

			return 3;
		}

		this.replayed();

		return 0;
	}

	// A loop that ends without an answer puts back what it raised.
	undeferred(u: number): void
	{
		if (u === 2)
			this.unbuilt = 0;
		else if (u === 3)
			this.replayed();
	}

	replayed(): void
	{
		const kept = this.keptRefusals.pop()!;

		this.refusedAt = kept.at;
		this.refused = kept.refused;
		this.resaid(kept.said);
	}

	retry(segment: number): boolean
	{
		for (let way = this.cursor - 1; way >= segment; way--)
		{
			if (this.ways[way * 2] < this.ways[way * 2 + 1])
			{
				this.ways[way * 2]++;
				this.count = way + 1;
				this.cursor = segment;
				this.retries++;

				if (this.kCount > 0)
					this.cut();

				return true;
			}
		}

		return false;
	}

	starts(at: number, literal: string): boolean
	{
		return this.text.startsWith(literal, at);
	}

	// How far the input agrees with a text it does not go on to match.
	agree(at: number, literal: string): number
	{
		let agreed = 0;

		while (agreed < literal.length && at + agreed < this.len && this.text.charCodeAt(at + agreed) === literal.charCodeAt(agreed))
			agreed++;

		return agreed;
	}

	// How far the input agrees with a text that ignores case: at each place one of the three characters the
	// text reads there, as the generator said them. The whole of it where it is matched.
	agreeFolded(at: number, one: string, two: string, three: string): number
	{
		let agreed = 0;

		while (agreed < one.length && at + agreed < this.len)
		{
			const unit = this.text.charCodeAt(at + agreed);

			if (unit !== one.charCodeAt(agreed) && unit !== two.charCodeAt(agreed) && unit !== three.charCodeAt(agreed))
				break;

			agreed++;
		}

		return agreed;
	}

	same(from: number, at: number, length: number): boolean
	{
		for (let i = 0; i < length; i++)
			if (this.text.charCodeAt(from + i) !== this.text.charCodeAt(at + i))
				return false;

		return true;
	}
}

// The words a refusal is said in, as the generated C# parser's Match<T>.Error says them over the sets it
// kept: the sets as said, by number (the mark of a cut list as -3), each as the items the C# parser keeps
// of it — a rule's own words marked with U+0000, a guard with U+0002 (its own words after a second U+0000).
// Where they name nothing, what is said otherwise: that more input was wanted, or that the rule did not match.
export function message(said: number[], items: string[][], otherwise: string): string
{
	const CUT = "\u0001";

	let expected: string[] = [];

	for (const one of said)
		if (one === -3)
			expected.push(CUT);
		else if (one >= 0)
			expected.push(...items[one]);

	expected = unguarded(expected, CUT);

	if (expected.length === 0)
		return otherwise;

	// A rule's own words are the whole answer.
	for (const item of expected)
		if (item.length > 0 && item.charCodeAt(0) === 0)
			return item.substring(1);

	const cut = expected.includes(CUT);
	const named: string[] = [];

	for (const item of expected)
		if (item !== CUT && !named.includes(item))
			named.push(item);

	if (named.length === 0)
		return "Expected many alternatives, among others.";

	const among = cut ? ", among others." : ".";

	return named.length === 1
		? "Expected " + named[0] + among
		: "Expected " + named.slice(0, named.length - 1).join(", ") + " or " + named[named.length - 1] + among;
}

// What is wanted without the guards that said no, where anything else is; where only guards are, the words
// of the first that has its own, or that they said no.
function unguarded(expected: string[], cut: string): string[]
{
	const isGuard = (item: string) => item.length > 0 && item.charCodeAt(0) === 2;

	const guards = expected.filter(isGuard).length;
	const others = expected.filter(item => !isGuard(item) && item !== cut).length;

	if (guards === 0)
		return expected;

	if (others > 0)
		return expected.filter(item => !isGuard(item));

	for (const item of expected)
		if (item.length > 1 && isGuard(item) && item.charCodeAt(1) === 0)
			return [item.substring(1)];

	const seen: string[] = [];

	for (const item of expected)
		if (isGuard(item) && !seen.includes(item))
			seen.push(item);

	return ["\u0000" + seen.map(item => item.substring(1)).join(" or ") + " said no."];
}
