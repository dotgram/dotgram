/* What every printed parser stands on: the input, the tape of decisions, the furthest refusal,
   the register a function leaves its value in, and the values themselves. Hand-written, once
   for every grammar.

   The input is UTF-8, read where it lies, and every position is a byte offset. What a character
   is, and how a literal compares, is the product runtime's (dotgram.h): a printed parser reads
   through its primitives, and nothing here knows UTF-8 of its own.

   Ownership: everything a reading makes - sequences, and whatever the host builds - comes out of
   the parser's arena and lives until the next reading begins. Nothing is freed one by one. */

#pragma once

#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "dotgram.h"

/* Built with RT_ALWAYS_INLINE (a measurement), every function here is inlined wherever it is
   called: the compiler then cannot take one out of line because a copy of the code that reads the
   tape back calls it too. */
#ifdef RT_ALWAYS_INLINE
#define RT_INLINE static inline __attribute__((always_inline))
#else
#define RT_INLINE static inline
#endif

/* Built with RT_SPLIT (a measurement, printed by a parser that asks for it), the helpers marked
   RT_HOT - those gcc leaves out of line in the code of a first reading once copies that read the
   tape back call them too - are inlined wherever they are called, and those copies call the cold
   instances at the end of this file instead: no out-of-line helper is shared by the two. */
#if defined(RT_SPLIT) && !defined(RT_ALWAYS_INLINE)
#define RT_HOT static inline __attribute__((always_inline))
#else
#define RT_HOT RT_INLINE
#endif

enum { V_NONE, V_TEXT, V_LIST, V_HOST };

struct List;

/* A value: nothing, a text of the input (from, to), a sequence, or what the host built. */
typedef struct Val
{
	int32_t kind;
	int32_t from, to;
	void   *ptr;
} Val;

/* A list a slot gathers, and the lengths it was shortened to (as the tape's cuts are kept: lengths
   and serials rise from the bottom): a record holding the list and its length stands for what it
   held only while it was never shortened below that length after the record was made. */
typedef struct List
{
	int32_t count, capacity;
	Val    *items;
	struct Cut *cuts;
	int32_t cutsTop, cutsSize;
} List;

typedef struct Chunk
{
	struct Chunk *next;
	size_t        used, size;
} Chunk;

/* What a resuming reading keeps: a record a turn begun or a statement ended, behind the sentinel
   that names the statement's entry on the tape. Flags: 1 a statement ended (else a turn began),
   2 it read, 4 it was made unbuilt. Base is where its slots' values begin in kv. */
typedef struct Kept
{
	int32_t key, owner, prev, pos, turns, flags, base, serial, shortened;
} Kept;

/* A cut remembered while any record is kept: the place cut to, and its serial. */
typedef struct Cut
{
	int32_t key, serial;
} Cut;

/* What was refused before an attempt that stood was read once more to be built. */
typedef struct KeptRefusal
{
	int32_t at, count;
	int32_t refused[64];

	/* The sets as said, a copy of its own. */
	int32_t *said;
	int32_t  saidCount, saidSize;
} KeptRefusal;

typedef struct Parser
{
	const char *text;
	int32_t     len;

	void *host;

	/* What the function that last returned built. */
	Val rv;

	/* Inside a look: nothing is recorded, and nothing is built. */
	int32_t quiet, unbuilt;

	/* The strength a function with binding powers is called at: put here by its call, taken at its entry. */
	int32_t strength;

	/* Which reading the publication being read is: the parts other readings keep fail here. */
	int32_t reading;

	int32_t refusedAt;
	int32_t refused[64];
	int32_t refusedCount;

	/* One past where the input ran out, as the C# parser marks it (Failure.OutOfInput): a refusal inside a look at
	   the end of the input, and a positive look refused where anything in it ran out, where it began. A refusal at
	   the place after the mark is starved: more input was wanted there. */
	int32_t outOfInput;

	/* The furthest refusal as the generated C# parser keeps it (Refuse_DotGram and the rest), sets told
	   apart by number as the C# parser tells its arrays apart by reference: the sets as said, the first
	   (RT_NOTHING where it named nothing) and then each that tied with it in order, the mark of a cut
	   list (RT_TRUNCATED) last where more than RT_TIE_CAP tied. */
	int32_t *said;
	int32_t  saidCount, saidSize;

	/* The reading that records only how far it got, as a published C# parse reads a refused input first. */
	bool silent;

	/* Per set, by number, printed with the parser: a guard's, and one that holds a rule's own words.
	   How many times each set is among the ties, and how many ties hold a rule's own words: what the
	   C# parser's counted list answers without a search. */
	const unsigned char *guarding, *spoken;
	int32_t              sets;
	int32_t             *tiedCount;
	int32_t              tiedSize, worded;

	/* The tape: a decision and the last value it can take, an entry. */
	int32_t *ways;
	int32_t  waysSize, count, cursor, retries;

	/* What a parser printed to count writes: functions entered and turns begun, decisions opened
	   or read back, turns gone straight to, host calls. A parser printed to be timed never
	   touches them. */
	int64_t kSteps, kEntered, kJumps, kHost;

	/* The records, a stack in the order of their keys (the cursor where each was made), cut with
	   the tape; the values of the slots they hold, a slot a value (a list as its pointer and its
	   length); and the head of each owner, beside the tape and never cleared: a head left from an
	   earlier owner or an earlier reading is told apart by the owner its record names. */
	Kept    *kept;
	int32_t  keptSize, kCount;
	Val     *kv;
	int32_t  kvSize, kvTop;
	int32_t *heads;
	int32_t  headsSize;

	/* Places with no slot of their own on the tape: an entry is named by its key (place, cursor,
	   position), each key a number that stands where a sentinel's slot stands for the heads. */
	int32_t *keyTable;
	int32_t  keyMask;
	int32_t *keys;
	int32_t  keyCount, keysSize;

	/* Wrong on purpose: a head is taken without asking whose it is (the test of the owner check). */
	bool anyOwner;

	/* The cuts made while any record is kept, those that matter: a later cut to a lower or equal
	   place takes the place of an earlier one, so places and serials rise from the bottom. A record
	   is stale once a cut remembered after it went to its key or below. */
	Cut    *cuts;
	int32_t cutsSize, cutTop, serial;

	/* How many times a list was shortened (List): a record is stale once a list it holds was
	   shortened below what it held after it was made. */
	int32_t shortened;

	/* Wrong on purpose: a record is taken whatever was cut after it (the test of the cut check). */
	bool noCutCheck;

	KeptRefusal *refusals;
	int32_t      refusalsSize, refusalsCount;

	Chunk *arena;

	/* Restart by budget (a measurement, printed by a parser that asks for it): what the first
	   reading has read again; how far its looks have reached; the readings given up and read again
	   from the start by the resuming set; whether the reading under way has been given up (tripped)
	   and the input's length it was given (len is poisoned to nought then); the host calls made
	   between the trip and the publication's test; the last refusal position a charge saw. At the
	   end, so that no other field moves. */
	int64_t reread;
	int32_t far, restarts;
	int32_t tripped, fullLen, lastRefusedAt;
	int64_t tripHost, callsAfterTrip;

	/* Where the reading met text that is not UTF-8, or -1: it stopped there (len is poisoned to nought, as for a
	   reading given up: see rt_notUtf8), and the publication answers so. */
	int32_t illFormed;
} Parser;

#define VAL_NONE ((Val){ V_NONE, 0, 0, NULL })

RT_HOT void *rt_alloc(Parser *P, size_t size)
{
	size = (size + 15) & ~(size_t)15;

	if (P->arena == NULL || P->arena->used + size > P->arena->size)
	{
		size_t room  = size > 65536 ? size : 65536;
		Chunk *chunk = malloc(sizeof(Chunk) + room);

		chunk->next = P->arena;
		chunk->used = 0;
		chunk->size = room;
		P->arena    = chunk;
	}

	void *at = (char *)(P->arena + 1) + P->arena->used;

	P->arena->used += size;

	return at;
}

#define RT_UNRECORDED (-1)
#define RT_NOTHING    (-2)
#define RT_TRUNCATED  (-3)
#define RT_TIE_CAP    16384

static inline void rt_said_push(Parser *P, int32_t expected)
{
	if (P->saidCount == P->saidSize)
	{
		P->saidSize = P->saidSize == 0 ? 64 : P->saidSize * 2;
		P->said     = realloc(P->said, sizeof(int32_t) * (size_t)P->saidSize);
	}

	P->said[P->saidCount++] = expected;
}

static inline int32_t rt_tied_count(Parser *P, int32_t expected)
{
	return expected < P->tiedSize ? P->tiedCount[expected] : 0;
}

/* The ties' list changed only through these, so that the counts stay its own. */
static void rt_tied(Parser *P, int32_t expected)
{
	if (expected >= 0)
	{
		if (expected >= P->tiedSize)
		{
			int32_t size = P->tiedSize == 0 ? 16 : P->tiedSize * 2;

			if (size <= expected)
				size = expected + 1;

			P->tiedCount = realloc(P->tiedCount, sizeof(int32_t) * (size_t)size);
			memset(P->tiedCount + P->tiedSize, 0, sizeof(int32_t) * (size_t)(size - P->tiedSize));
			P->tiedSize = size;
		}

		P->tiedCount[expected]++;

		if (P->spoken[expected])
			P->worded++;
	}

	rt_said_push(P, expected);
}

static void rt_untie(Parser *P, int32_t at)
{
	int32_t expected = P->said[at];

	if (expected >= 0)
	{
		P->tiedCount[expected]--;

		if (P->spoken[expected])
			P->worded--;
	}

	memmove(P->said + at, P->said + at + 1, sizeof(int32_t) * (size_t)(P->saidCount - at - 1));
	P->saidCount--;
}

static void rt_untie_from(Parser *P, int32_t from)
{
	while (P->saidCount > from)
		rt_untie(P, P->saidCount - 1);
}

static void rt_untie_all(Parser *P)
{
	rt_untie_from(P, 1);
	P->saidCount = 0;
}

/* A set that tied (Tie_DotGram): kept while fewer than the cap tied, then the mark of the cut once,
   then nothing; a guard's only below the cap and once, and at the cap a guard gives its place up. */
static __attribute__((noinline, unused)) void rt_tie(Parser *P, int32_t expected)
{
	int32_t ties = P->saidCount - 1;

	if (P->guarding[expected])
	{
		if (ties < RT_TIE_CAP && P->said[0] != expected && rt_tied_count(P, expected) == 0)
			rt_tied(P, expected);

		return;
	}

	if (ties < RT_TIE_CAP)
	{
		rt_tied(P, expected);

		return;
	}

	if (ties > RT_TIE_CAP)
		return;

	for (int32_t at = P->saidCount - 1; at >= 1; at--)
		if (P->said[at] >= 0 && P->guarding[P->said[at]])
		{
			rt_untie(P, at);
			rt_tied(P, expected);

			return;
		}

	rt_tied(P, RT_TRUNCATED);
}

RT_INLINE void rt_begin(Parser *P, const char *text, int32_t len)
{
	while (P->arena != NULL)
	{
		Chunk *next = P->arena->next;

		free(P->arena);
		P->arena = next;
	}

	if (P->ways == NULL)
	{
		P->waysSize = 64;
		P->ways     = malloc(sizeof(int32_t) * 64);
		P->heads    = malloc(sizeof(int32_t) * 64);
		P->headsSize = 64;
	}

	P->text         = text;
	P->len          = len;
	P->rv           = VAL_NONE;
	P->quiet        = 0;
	P->unbuilt      = 0;
	P->refusedAt    = -1;
	P->outOfInput   = 0;
	P->refusedCount = 0;
	rt_untie_all(P);
	P->count        = 0;
	P->cursor       = 0;
	P->retries      = 0;
	P->kSteps       = 0;
	P->kEntered     = 0;
	P->kJumps       = 0;
	P->kHost        = 0;
	P->kCount       = 0;
	P->cutTop       = 0;
	P->serial       = 0;
	P->shortened    = 0;
	P->kvTop        = 0;
	P->refusalsCount = 0;
	P->reread        = 0;
	P->far           = -1;
	P->tripped       = 0;
	P->fullLen       = len;
	P->lastRefusedAt = -1;
	P->illFormed     = -1;

	if (P->keyCount > 0)
	{
		memset(P->keyTable, 0xff, sizeof(int32_t) * (size_t)(P->keyMask + 1));
		P->keyCount = 0;
	}
}


/* A refusal inside a look, at the end of the input: the look it is in ran out, if it is refused. */
static inline void rt_ranOut(Parser *P, int32_t at)
{
	if (at + 1 > P->outOfInput)
		P->outOfInput = at + 1;
}

/* A refusal: furthest, it clears what was said short of it (one that names nothing too); where the
   reading stands, a set ties unless it is the first or the last tie; a guard's set is said once. Only
   how far, on the reading that records nothing else. The sets recorded, once each, for the head line. A
   place that records nothing (RT_UNRECORDED) is never printed as a refusal, so never comes here. */
RT_HOT void rt_refuse(Parser *P, int32_t at, int32_t expected)
{
	if (P->silent)
	{
		if (at > P->refusedAt)
			P->refusedAt = at;

		return;
	}

	if (at > P->refusedAt)
	{
		P->refusedAt    = at;
		P->refusedCount = 0;
		rt_untie_all(P);
		rt_said_push(P, expected);
	}
	else if (expected >= 0 && at == P->refusedAt && P->said[0] != expected && !(P->saidCount > 1 && P->said[P->saidCount - 1] == expected))
		rt_tie(P, expected);

	if (at != P->refusedAt || expected < 0)
		return;

	for (int32_t i = 0; i < P->refusedCount; i++)
		if (P->refused[i] == expected)
			return;

	if (P->refusedCount < 64)
		P->refused[P->refusedCount++] = expected;
}

/* What a choice wanted, said over what the call that begins its widest group said at the same place
   (Refuse_DotGram_Over): what the call said there goes for it - all of it where nothing was recorded
   there before the call (stood below 0), otherwise the ties after the first that many - unless what is
   there holds a rule's own words; and the set the call said is dropped for it. */
static __attribute__((noinline, unused)) void rt_refuseOver(Parser *P, int32_t at, int32_t expected, int32_t covered, int32_t stood)
{
	if (!P->silent && at == P->refusedAt && !(P->saidCount > 0 && P->said[0] >= 0 && P->spoken[P->said[0]]) && P->worded == 0)
	{
		if (stood < 0)
		{
			rt_untie_all(P);
			rt_said_push(P, expected);
			P->refusedCount = 1;
			P->refused[0]   = expected;

			return;
		}

		rt_untie_from(P, 1 + stood);
	}

	if (!P->silent && at == P->refusedAt)
	{
		if (P->saidCount > 0 && P->said[0] == covered)
			P->said[0] = expected;

		if (rt_tied_count(P, covered) > 0)
			for (int32_t i = 1; i < P->saidCount; i++)
				if (P->said[i] == covered)
				{
					rt_untie(P, i);
					break;
				}

		P->refusedCount = 0;

		for (int32_t i = 0; i < P->saidCount; i++)
		{
			int32_t one = P->said[i], held = 0;

			for (int32_t j = 0; j < P->refusedCount; j++)
				held |= P->refused[j] == one;

			if (one >= 0 && !held && P->refusedCount < 64)
				P->refused[P->refusedCount++] = one;
		}
	}

	rt_refuse(P, at, expected);
}

/* How many sets tied after the first where the reading stands, before a call: -1 where nothing is recorded there yet. */
static inline int32_t rt_stoodAt(Parser *P, int32_t p)
{
	return P->refusedAt < p ? -1 : P->saidCount - 1;
}

/* Whether what is recorded where the reading stands furthest names nothing: no set, or one that names nothing, alone. */
static inline int32_t rt_namesNothing(Parser *P)
{
	return P->saidCount == 0 || (P->saidCount == 1 && P->said[0] < 0);
}

/* The name of a rule that reads one lexeme, said where a call of it refused having read nothing, over what the call
   said there (Refuse_DotGram_Named): all of it where nothing was named there before the call (stood below 0), otherwise
   the ties after the first that many - unless what is there holds a rule's own words. Where the call named nothing
   there, nothing is said for it either; quiet, nothing at all. */
static __attribute__((noinline, unused)) void rt_refuseNamed(Parser *P, int32_t at, int32_t expected, int32_t stood)
{
	if (P->silent || at != P->refusedAt)
		return;

	/* Only what the call recorded: words recorded before it stay, and are the whole answer still. */
	for (int32_t i = stood < 0 ? 0 : 1 + stood; i < P->saidCount; i++)
		if (P->said[i] >= 0 && P->spoken[P->said[i]])
			return;

	if (stood < 0)
	{
		if (rt_namesNothing(P))
			return;

		rt_untie_all(P);
		rt_said_push(P, expected);
		P->refusedCount = 1;
		P->refused[0]   = expected;

		return;
	}

	if (P->saidCount - 1 <= stood)
		return;

	rt_untie_from(P, 1 + stood);
	P->refusedCount = 0;

	for (int32_t i = 0; i < P->saidCount; i++)
	{
		int32_t one = P->said[i], held = 0;

		for (int32_t j = 0; j < P->refusedCount; j++)
			held |= P->refused[j] == one;

		if (one >= 0 && !held && P->refusedCount < 64)
			P->refused[P->refusedCount++] = one;
	}

	rt_refuse(P, at, expected);
}

/* How many sets tied where the furthest refusal stands, before a call of a rule the engine scans first: -1 where what
   stands there names nothing (Refuse_DotGram_Gave). */
static inline int32_t rt_gaveTied(Parser *P)
{
	return P->saidCount == 0 || P->said[0] < 0 ? -1 : P->saidCount - 1;
}

/* What such a call recorded, given back where it matched (Refuse_DotGram_Gave): where the furthest refusal moved on, it
   goes back to where it stood with nothing named there; where it stood still, the later ties are taken back. */
static __attribute__((noinline, unused)) void rt_gave(Parser *P, int32_t at, int32_t outOfInput, int32_t tied)
{
	P->outOfInput = outOfInput;

	if (P->refusedAt != at || tied < 0)
	{
		P->refusedAt    = at;
		P->refusedCount = 0;
		rt_untie_all(P);

		return;
	}

	if (P->saidCount - 1 <= tied)
		return;

	rt_untie_from(P, 1 + tied);
	P->refusedCount = 0;

	for (int32_t i = 0; i < P->saidCount; i++)
	{
		int32_t one = P->said[i], held = 0;

		for (int32_t j = 0; j < P->refusedCount; j++)
			held |= P->refused[j] == one;

		if (one >= 0 && !held && P->refusedCount < 64)
			P->refused[P->refusedCount++] = one;
	}
}

/* How many sets tied after the first where the reading stands, before a call of a lexeme: -1 where nothing is recorded
   there yet, or what is recorded there names nothing. */
static inline int32_t rt_namedAt(Parser *P, int32_t p)
{
	return P->refusedAt < p || rt_namesNothing(P) ? -1 : P->saidCount - 1;
}

RT_HOT int32_t rt_enter(Parser *P, int32_t last)
{
	if (P->cursor < P->count)
		return P->cursor++;

	if (P->count * 2 + 2 > P->waysSize)
	{
		P->waysSize *= 2;
		P->ways      = realloc(P->ways, sizeof(int32_t) * (size_t)P->waysSize);
		if (P->waysSize > P->headsSize)
		{
			P->headsSize = P->waysSize;
			P->heads     = realloc(P->heads, sizeof(int32_t) * (size_t)P->headsSize);
		}
	}

	P->ways[P->count * 2]     = 0;
	P->ways[P->count * 2 + 1] = last;
	P->count++;
	P->cursor = P->count;

	return P->count - 1;
}

RT_INLINE int32_t rt_enterCounted(Parser *P, int32_t last)
{
	P->kEntered++;

	return rt_enter(P, last);
}

/* What a parser printed to measure the least cost of its kept statements calls where the tape is
   read back: out of line, and nothing in it but a count, so that the entry is one compare. */
static __attribute__((noinline)) void rt_slow(Parser *P)
{
	P->kJumps++;
}

/* The number of an entry into a place with no slot on the tape, where the tape is read back: the
   same place entered at the same cursor and position is the same entry, and finds its records. */
RT_INLINE int32_t rt_key(Parser *P, int32_t place, int32_t cursor, int32_t pos)
{
	if (P->keyTable == NULL || (P->keyCount + 1) * 2 > P->keyMask + 1)
	{
		int32_t size = P->keyTable == NULL ? 256 : (P->keyMask + 1) * 2;

		free(P->keyTable);
		P->keyTable = malloc(sizeof(int32_t) * (size_t)size);
		P->keyMask  = size - 1;
		memset(P->keyTable, 0xff, sizeof(int32_t) * (size_t)size);

		for (int32_t id = 0; id < P->keyCount; id++)
		{
			uint32_t again = ((uint32_t)P->keys[id * 3] * 0x9E3779B1u) ^ ((uint32_t)P->keys[id * 3 + 1] * 0x85EBCA77u) ^ ((uint32_t)P->keys[id * 3 + 2] * 0xC2B2AE3Du);

			again ^= again >> 15;

			while (P->keyTable[again & (uint32_t)P->keyMask] >= 0)
				again++;

			P->keyTable[again & (uint32_t)P->keyMask] = id;
		}
	}

	uint32_t h = ((uint32_t)place * 0x9E3779B1u) ^ ((uint32_t)cursor * 0x85EBCA77u) ^ ((uint32_t)pos * 0xC2B2AE3Du);

	h ^= h >> 15;

	for (;; h++)
	{
		int32_t id = P->keyTable[h & (uint32_t)P->keyMask];

		if (id < 0)
		{
			id = P->keyCount++;

			if (P->keyCount * 3 > P->keysSize)
			{
				P->keysSize = P->keysSize == 0 ? 192 : P->keysSize * 2;
				P->keys     = realloc(P->keys, sizeof(int32_t) * (size_t)P->keysSize);
			}

			if (P->keyCount > P->headsSize)
			{
				P->headsSize *= 2;
				P->heads      = realloc(P->heads, sizeof(int32_t) * (size_t)P->headsSize);
			}

			P->keys[id * 3]     = place;
			P->keys[id * 3 + 1] = cursor;
			P->keys[id * 3 + 2] = pos;
			P->heads[id]        = -1;
			P->keyTable[h & (uint32_t)P->keyMask] = id;

			return id;
		}

		if (P->keys[id * 3] == place && P->keys[id * 3 + 1] == cursor && P->keys[id * 3 + 2] == pos)
			return id;
	}
}

/* A sentinel opened where the tape is read for the first time: a decision that can never move. */
RT_INLINE int32_t rt_sentinel(Parser *P)
{
	return rt_enter(P, 0);
}

/* The tape was cut: what was kept of places no longer behind it goes, and the cut is remembered
   for the records below the top it makes stale. */
RT_HOT void rt_cut(Parser *P)
{
	while (P->kCount > 0 && P->kept[P->kCount - 1].key >= P->count)
	{
		Kept *last = &P->kept[--P->kCount];

		P->heads[last->owner] = last->prev;
		P->kvTop              = last->base;
	}

	if (P->kCount == 0)
	{
		P->cutTop = 0;

		return;
	}

	while (P->cutTop > 0 && P->cuts[P->cutTop - 1].key >= P->count)
		P->cutTop--;

	if (P->cutTop == P->cutsSize)
	{
		P->cutsSize = P->cutsSize == 0 ? 64 : P->cutsSize * 2;
		P->cuts     = realloc(P->cuts, sizeof(Cut) * (size_t)P->cutsSize);
	}

	P->cuts[P->cutTop++] = (Cut){ P->count, ++P->serial };
}

/* Whether a cut remembered after the serial went to the key or below. */
RT_INLINE bool rt_cut_after(Parser *P, int32_t serial, int32_t key)
{
	int32_t top = P->cutTop - 1;

	if (top < 0 || P->cuts[top].serial <= serial)
		return false;

	if (P->cuts[top].key <= key)
		return true;

	int32_t low = 0, high = top;

	while (low < high)
	{
		int32_t middle = (low + high) / 2;

		if (P->cuts[middle].serial > serial)
			high = middle;
		else
			low = middle + 1;
	}

	return P->cuts[low].key <= key;
}

RT_HOT void rt_next(Parser *P, int32_t way, int32_t value)
{
	P->ways[way * 2] = value;
	P->count         = way + 1;
	P->cursor        = way + 1;

	if (P->kCount > 0)
		rt_cut(P);
}

/* Whether every list a record holds still holds, at its front, what it held when the record was made. */
static __attribute__((noinline)) bool rt_lists_hold(Parser *P, int32_t h)
{
	int32_t end = h + 1 < P->kCount ? P->kept[h + 1].base : P->kvTop;

	for (int32_t i = P->kept[h].base; i < end; i++)
	{
		List *list = P->kv[i].kind == V_LIST ? (List *)P->kv[i].ptr : NULL;

		if (list == NULL || list->cutsTop == 0 || list->cuts[list->cutsTop - 1].serial <= P->kept[h].shortened)
			continue;

		/* The shortest it was cut to since the record is the first cut remembered after it. */
		int32_t low = 0, high = list->cutsTop - 1;

		while (low < high)
		{
			int32_t middle = (low + high) / 2;

			if (list->cuts[middle].serial > P->kept[h].shortened)
				high = middle;
			else
				low = middle + 1;
		}

		if (list->cuts[low].key < P->kv[i].from)
			return false;
	}

	return true;
}

/* The latest good record of a sentinel's entry, or -1: a head left from an earlier entry or
   reading names another owner; stale records on the way are passed over and the head moves on. */
RT_INLINE int32_t rt_head(Parser *P, int32_t sentinel)
{
	int32_t h = P->heads[sentinel];

	while (h >= 0 && h < P->kCount && (P->anyOwner || P->kept[h].owner == sentinel))
	{
		if (P->noCutCheck || (P->kept[h].key < P->count && !rt_cut_after(P, P->kept[h].serial, P->kept[h].key) &&
			(P->kept[h].shortened == P->shortened || rt_lists_hold(P, h))))
		{
			P->heads[sentinel] = h;

			return h;
		}

		h = P->kept[h].prev;
	}

	return -1;
}

/* Whether a record can stand for what the reading would do: one made while building, always; one
   made unbuilt, only in a reading that builds nothing. */
RT_INLINE bool rt_usable(Parser *P, int32_t h)
{
	return (P->kept[h].flags & 4) == 0 || P->unbuilt > 0;
}

/* A record of where a turn began (end false) or a statement ended, at the cursor, where one is
   wanted: none of the owner yet, a later turn than its last, or one made unbuilt where this reading
   builds. The index, whose n slots the caller fills, or -1. */
RT_INLINE int32_t rt_keep(Parser *P, int32_t owner, bool end, int32_t p, int32_t turns, bool read, int32_t n)
{
	int32_t key = P->cursor;
	int32_t h   = rt_head(P, owner);

	if (h >= 0 && !(end ? (P->kept[h].flags & 1) == 0 : (P->kept[h].flags & 1) == 0 && P->kept[h].turns < turns) && rt_usable(P, h))
		return -1;

	if (P->kCount == P->keptSize)
	{
		P->keptSize = P->keptSize == 0 ? 64 : P->keptSize * 2;
		P->kept     = realloc(P->kept, sizeof(Kept) * (size_t)P->keptSize);
	}

	if (P->kvTop + n > P->kvSize)
	{
		P->kvSize = P->kvTop + n > P->kvSize * 2 ? P->kvTop + n : (P->kvSize == 0 ? 64 : P->kvSize * 2);
		P->kv     = realloc(P->kv, sizeof(Val) * (size_t)P->kvSize);
	}

	int32_t i = P->kCount++;

	P->kept[i] = (Kept){ key, owner, h, p, turns, (end ? 1 : 0) | (read ? 2 : 0) | (P->unbuilt > 0 ? 4 : 0), P->kvTop, P->serial, P->shortened };
	P->kvTop  += n;
	P->heads[owner] = i;

	return i;
}

/* What the tape and the records hold on to, in bytes, as allocated. */
RT_INLINE int64_t rt_held(Parser *P)
{
	return (int64_t)P->waysSize * 4 + (int64_t)P->waysSize * 4 + (int64_t)P->keptSize * (int64_t)sizeof(Kept) + (int64_t)P->kvSize * (int64_t)sizeof(Val);
}

/* After a reading: storage grown past the bound (in entries of the tape) goes back to its first
   size, so that one long refusal does not keep its arrays for every reading after it. */
RT_INLINE void rt_release(Parser *P, int32_t bound)
{
	if (P->waysSize > bound * 2)
	{
		P->waysSize = 64;
		P->ways     = realloc(P->ways, sizeof(int32_t) * 64);
		P->heads    = realloc(P->heads, sizeof(int32_t) * 64);
		P->headsSize = 64;
	}

	if (P->keysSize > bound * 3)
	{
		P->keysSize = 0;
		P->keyMask  = 0;
		P->keyCount = 0;
		free(P->keys);
		free(P->keyTable);
		P->keys     = NULL;
		P->keyTable = NULL;
	}

	if (P->keptSize > bound)
	{
		P->keptSize = 64;
		P->kept     = realloc(P->kept, sizeof(Kept) * 64);
	}

	if (P->kvSize > bound)
	{
		P->kvSize = 64;
		P->kv     = realloc(P->kv, sizeof(Val) * 64);
	}
}

/* A way given back: the first is read building still; the second, where the reading was building, stops building. */
RT_INLINE int32_t rt_retried(Parser *P, int32_t u)
{
	if (u == 1)
	{
		P->unbuilt = 1;

		return 2;
	}

	return u == 0 && P->unbuilt == 0 ? 1 : u;
}

RT_HOT void rt_replayed(Parser *P)
{
	KeptRefusal *kept = &P->refusals[--P->refusalsCount];

	P->refusedAt    = kept->at;
	P->refusedCount = kept->count;
	memcpy(P->refused, kept->refused, sizeof(int32_t) * (size_t)kept->count);

	/* The said list put back from the copy, counted again. */
	rt_untie_all(P);

	if (kept->saidCount > 0)
		rt_said_push(P, kept->said[0]);

	for (int32_t i = 1; i < kept->saidCount; i++)
		rt_tied(P, kept->said[i]);
}

/* An attempt stood after the loop stopped building: it is read once more, built, from the loop's
   start (3); or that reading stood, and what it said of a refusal is taken back (0). */
RT_HOT int32_t rt_stood(Parser *P, int32_t u, int32_t segment)
{
	if (u == 2)
	{
		if (P->refusalsCount == P->refusalsSize)
		{
			P->refusalsSize = P->refusalsSize == 0 ? 8 : P->refusalsSize * 2;
			P->refusals     = realloc(P->refusals, sizeof(KeptRefusal) * (size_t)P->refusalsSize);

			for (int32_t i = P->refusalsCount; i < P->refusalsSize; i++)
			{
				P->refusals[i].said      = NULL;
				P->refusals[i].saidSize  = 0;
				P->refusals[i].saidCount = 0;
			}
		}

		KeptRefusal *kept = &P->refusals[P->refusalsCount++];

		kept->at    = P->refusedAt;
		kept->count = P->refusedCount;
		memcpy(kept->refused, P->refused, sizeof(int32_t) * (size_t)P->refusedCount);

		if (kept->saidSize < P->saidCount)
		{
			kept->saidSize = P->saidCount;
			kept->said     = realloc(kept->said, sizeof(int32_t) * (size_t)kept->saidSize);
		}

		kept->saidCount = P->saidCount;
		memcpy(kept->said, P->said, sizeof(int32_t) * (size_t)P->saidCount);
		P->unbuilt = 0;
		P->cursor  = segment;

		return 3;
	}

	rt_replayed(P);

	return 0;
}

/* A loop that ends without an answer puts back what it raised. */
RT_HOT void rt_undeferred(Parser *P, int32_t u)
{
	if (u == 2)
		P->unbuilt = 0;
	else if (u == 3)
		rt_replayed(P);
}

RT_HOT bool rt_retry(Parser *P, int32_t segment)
{
	for (int32_t way = P->cursor - 1; way >= segment; way--)
	{
		if (P->ways[way * 2] < P->ways[way * 2 + 1])
		{
			P->ways[way * 2]++;
			P->count  = way + 1;
			P->cursor = segment;
			P->retries++;

			if (P->kCount > 0)
				rt_cut(P);

			return true;
		}
	}

	return false;
}

/* What a reading cannot do yet, said and the process ended: nothing that could be taken for an answer. */
static __attribute__((noinline, cold, noreturn, unused)) void rt_unread(const char *what)
{
	fprintf(stderr, "not read yet: %s\n", what);
	abort();
}

/* The reading met text that is not UTF-8 at `at`: the publication answers so, at the first place met, whatever
   the reading answers. The length is poisoned to nought, so that a function entered after fails at once; the
   frames already open read on with the length they took, which keeps their reads within the text, and what
   makes the answer right is the place recorded first, not the poisoning: nothing past it is taken. */
static __attribute__((noinline, cold, unused)) void rt_notUtf8(Parser *P, int32_t at)
{
	if (P->illFormed < 0)
		P->illFormed = at;

	P->len = 0;
}

/* The character at p, below the length: its unit in *c and how many bytes it takes; 0 where the text is not
   UTF-8 there, or a character of four bytes, which the reading does not read yet: it stops either way. */
RT_INLINE int32_t rt_decode(Parser *P, int32_t len, int32_t p, int32_t *c)
{
	uint32_t unit  = 0;
	uint32_t width = dotgram_utf8_step(P->text, (size_t)len, (size_t)p, &unit);

	if (width == 0)
	{
		rt_notUtf8(P, p);
		return 0;
	}

	*c = (int32_t)unit;

	return (int32_t)width;
}

/* The unit of the element at p, below the length, without reading it: -1 where the text is not UTF-8 there, for a
   test that may only say yes too often. */
RT_INLINE int32_t rt_peek(Parser *P, int32_t len, int32_t p)
{
	uint32_t unit  = 0;
	uint32_t width = dotgram_utf8_step(P->text, (size_t)len, (size_t)p, &unit);

	return width == 0 ? -1 : (int32_t)unit;
}

/* The literals compare as their UTF-8 bytes, within the length as it stands (nought, for a reading that stopped). */
RT_HOT bool rt_starts(Parser *P, int32_t at, const char *literal, int32_t size)
{
	return at <= P->len && dotgram_utf8_starts(P->text, (size_t)P->len, (size_t)at, literal, (size_t)size);
}

/* How far the input agrees with a text it does not go on to match, in bytes, to the start of the character where they part. */
RT_HOT int32_t rt_agree(Parser *P, int32_t at, const char *literal, int32_t size)
{
	return at > P->len ? 0 : (int32_t)dotgram_utf8_agree(P->text, (size_t)P->len, (size_t)at, literal, (size_t)size);
}

/* How far the input agrees with a text that ignores case, in characters, each read as one of the three spellings the
   generator said for it: all of them where it is matched. The bytes they took in *taken. */
RT_HOT int32_t rt_agreeFolded(Parser *P, int32_t at, const char *one, const char *two, const char *three, int32_t characters, int32_t *taken)
{
	size_t read = 0;

	if (at > P->len)
	{
		*taken = 0;
		return 0;
	}

	size_t agreed = dotgram_utf8_agree_folded(P->text, (size_t)P->len, (size_t)at, one, two, three, (size_t)characters, &read);

	*taken = (int32_t)read;

	return (int32_t)agreed;
}

/* How far the input agrees with a literal that holds a half without its pair, read a unit at a time: its units
   agreed, the bytes they took in *taken. */
RT_HOT int32_t rt_agreeHalves(Parser *P, int32_t at, const char *literal, int32_t units, int32_t *taken)
{
	return rt_agreeFolded(P, at, literal, literal, literal, units, taken);
}

/* The bytes such a literal agrees with, where it is not matched: how far a run of literals says it got. */
RT_HOT int32_t rt_agreedHalves(Parser *P, int32_t at, const char *literal, int32_t units)
{
	int32_t taken = 0;

	rt_agreeHalves(P, at, literal, units, &taken);

	return taken;
}

/* Whether the input begins with such a literal. */
RT_HOT bool rt_startsHalves(Parser *P, int32_t at, const char *literal, int32_t units)
{
	int32_t taken = 0;

	return rt_agreeHalves(P, at, literal, units, &taken) == units;
}

/* Whether the input at `at` holds the bound text of `length` bytes at `from` again, unit for unit. */
RT_INLINE bool rt_same(Parser *P, int32_t from, int32_t at, int32_t length)
{
	return dotgram_utf8_same(P->text, (size_t)P->len, (size_t)from, (size_t)at, (size_t)length);
}

/* How many of a grammar's elements the input between two positions holds: a slice that begins between the halves
   of a character of four bytes holds its second half too. */
RT_INLINE int32_t rt_units(Parser *P, int32_t from, int32_t to)
{
	if (from >= to)
		return 0;

	return (int32_t)dotgram_utf8_units(P->text + from, (size_t)(to - from)) + dotgram_utf8_between_halves(P->text, (size_t)P->fullLen, (size_t)from);
}

RT_INLINE Val val_text(int32_t from, int32_t to)
{
	return (Val){ V_TEXT, from, to, NULL };
}

RT_INLINE Val val_host(void *built)
{
	return (Val){ V_HOST, 0, 0, built };
}

RT_HOT List *list_add(Parser *P, List *list, Val value)
{
	if (list == NULL)
	{
		list           = rt_alloc(P, sizeof(List));
		list->count    = 0;
		list->capacity = 4;
		list->items    = rt_alloc(P, sizeof(Val) * 4);
		list->cuts     = NULL;
		list->cutsTop  = 0;
		list->cutsSize = 0;
	}

	if (list->count == list->capacity)
	{
		Val *grown = rt_alloc(P, sizeof(Val) * (size_t)list->capacity * 2);

		memcpy(grown, list->items, sizeof(Val) * (size_t)list->count);
		list->items     = grown;
		list->capacity *= 2;
	}

	list->items[list->count++] = value;

	return list;
}

/* The values a list holds now, as a sequence that no later turn changes. */
RT_HOT Val val_items(Parser *P, List *list)
{
	List *copy = rt_alloc(P, sizeof(List));

	copy->count    = list == NULL ? 0 : list->count;
	copy->capacity = copy->count;
	copy->cuts     = NULL;
	copy->cutsTop  = 0;
	copy->cutsSize = 0;
	copy->items    = copy->count == 0 ? NULL : rt_alloc(P, sizeof(Val) * (size_t)copy->count);

	if (copy->count > 0)
		memcpy(copy->items, list->items, sizeof(Val) * (size_t)copy->count);

	return (Val){ V_LIST, 0, 0, copy };
}

/* A list that held more, shortened, and the shortening remembered (List). */
static __attribute__((noinline)) void rt_shortened(Parser *P, List *list, int32_t count)
{
	list->count = count;

	while (list->cutsTop > 0 && list->cuts[list->cutsTop - 1].key >= count)
		list->cutsTop--;

	if (list->cutsTop == list->cutsSize)
	{
		int32_t size  = list->cutsSize == 0 ? 4 : list->cutsSize * 2;
		Cut    *grown = rt_alloc(P, sizeof(Cut) * (size_t)size);

		if (list->cutsTop > 0)
			memcpy(grown, list->cuts, sizeof(Cut) * (size_t)list->cutsTop);

		list->cuts     = grown;
		list->cutsSize = size;
	}

	list->cuts[list->cutsTop++] = (Cut){ count, ++P->shortened };
}

/* A list put back to a length it held: shortened where it holds more. Always written in place: a
   test and a call, which no inlining decision of the compiler's should move between the copies. */
static inline __attribute__((always_inline)) void rt_shorten(Parser *P, List *list, int32_t count)
{
	if (list->count > count)
		rt_shortened(P, list, count);
}

#ifdef RT_RESTART
#include <stdio.h>

#ifndef RT_BUDGET
#define RT_BUDGET 8
#endif

int32_t parse_resuming(Parser *P, const char *entry);

/* What a charge is broken by: a promise of the reading, said and the process ended. */
static __attribute__((noinline, cold, noreturn, unused)) void rt_broken(const char *what)
{
	fprintf(stderr, "restart by budget: %s\n", what);
	abort();
}

/* A reading again of a region of the first reading, from start, where its retry was found: what it
   reads again is charged, at least one, from start to the furthest position the reading has refused
   at aloud or a look of it has reached. Past RT_BUDGET times the input's length plus one the reading
   is given up: poisoned, so that every inspection after fails at once (the length is nought, while
   what was captured still cuts the input itself) and every reading again declines. The answer is
   whether the retry goes ahead. */
static __attribute__((noinline, cold, unused)) bool rt_charge(Parser *P, int32_t start)
{
	if (P->tripped)
		return false;

	if (P->refusedAt < P->lastRefusedAt)
		rt_broken("the furthest refusal moved back");

	P->lastRefusedAt = P->refusedAt;

	int32_t pos = P->far > P->refusedAt ? P->far : P->refusedAt;

	P->reread += pos - start > 1 ? pos - start : 1;

	if (P->reread <= (int64_t)RT_BUDGET * (P->fullLen + 1))
		return true;

	P->tripped  = 1;
	P->tripHost = P->kHost;
	P->len      = 0;

	return false;
}

/* The first reading given up: the tape, the records, the refusal and the counter as a reading
   begins, for the resuming set to read the input again from the start. What was built stays in the
   arena. Every table of the first reading is then empty, which is asserted. */
static __attribute__((noinline, cold, unused)) void rt_restarted(Parser *P)
{
	P->callsAfterTrip = P->kHost - P->tripHost;
	P->len            = P->fullLen;
	P->tripped        = 0;
	P->rv             = VAL_NONE;
	P->quiet          = 0;
	P->unbuilt        = 0;
	P->refusedAt      = -1;
	P->outOfInput     = 0;
	P->refusedCount   = 0;
	rt_untie_all(P);
	P->count          = 0;
	P->cursor         = 0;
	P->kCount         = 0;
	P->cutTop         = 0;
	P->serial         = 0;
	P->shortened      = 0;
	P->kvTop          = 0;
	P->refusalsCount  = 0;
	P->far            = -1;
	P->reread         = 0;
	P->lastRefusedAt  = -1;
	P->restarts++;

	if (P->keyCount > 0)
	{
		memset(P->keyTable, 0xff, sizeof(int32_t) * (size_t)(P->keyMask + 1));
		P->keyCount = 0;
	}

	if (P->kCount != 0 || P->cutTop != 0 || P->kvTop != 0 || P->keyCount != 0 || P->refusalsCount != 0 || P->refusedAt != -1 ||
		P->refusedCount != 0 || P->far != -1 || P->reread != 0 || P->count != 0)
		rt_broken("a table of the first reading is not empty after the restart");
}

/* The publication's one test after the first reading: given up, nothing of it leaves - the input is
   read again from the start by the resuming set. */
RT_INLINE int32_t rt_first(Parser *P, int32_t read, const char *entry)
{
	if (P->tripped)
	{
		rt_restarted(P);

		return parse_resuming(P, entry);
	}

	return read;
}

/* RT_NO_COUNTER (a measurement): the first reading printed with no counter at all, to be held to the
   parser without it, character for character after preprocessing: no charge on an edge, a look's end raises nothing, and a
   refusal in a function an unbounded look reaches is the ordinary one. */
#ifdef RT_NO_COUNTER
#define RT_AND_CHARGE(P, start)
#define RT_OR_NOT_CHARGE(P, start)
#define RT_LOOK(P, start, reach)
#define RT_REFUSE_FAR(P, at, expected) if ((P)->quiet == 0) { if ((at) >= (P)->refusedAt) rt_refuse(P, at, expected); } else if ((at) >= (P)->len) rt_ranOut(P, at)
#define RT_REFUSE_FAR_cold(P, at, expected) if ((P)->quiet == 0) { if ((at) >= (P)->refusedAt) rt_refuse_cold(P, at, expected); } else if ((at) >= (P)->len) rt_ranOut(P, at)
#else
#define RT_AND_CHARGE(P, start) && rt_charge(P, start)
#define RT_OR_NOT_CHARGE(P, start) || !rt_charge(P, start)
#define RT_LOOK(P, start, reach) if ((start) + (reach) > (P)->far) (P)->far = (start) + (reach);
#define RT_REFUSE_FAR(P, at, expected) if ((P)->quiet == 0) { if ((at) >= (P)->refusedAt) rt_refuse(P, at, expected); } else { if ((at) > (P)->far) rt_far(P, at); if ((at) >= (P)->len) rt_ranOut(P, at); }
#define RT_REFUSE_FAR_cold(P, at, expected) if ((P)->quiet == 0) { if ((at) >= (P)->refusedAt) rt_refuse_cold(P, at, expected); } else { if ((at) > (P)->far) rt_far(P, at); if ((at) >= (P)->len) rt_ranOut(P, at); }
#endif

/* A refusal inside a look whose reach is unbounded: the furthest that look has read. */
static __attribute__((noinline, cold, unused)) void rt_far(Parser *P, int32_t at)
{
	P->far = at;
}
#endif

#ifdef RT_SPLIT
#define RT_COLD static __attribute__((noinline, cold, unused))

RT_COLD void rt_refuse_cold(Parser *P, int32_t at, int32_t expected) { rt_refuse(P, at, expected); }
RT_COLD int32_t rt_enter_cold(Parser *P, int32_t last) { return rt_enter(P, last); }
RT_COLD void rt_cut_cold(Parser *P) { rt_cut(P); }
RT_COLD void rt_next_cold(Parser *P, int32_t way, int32_t value) { rt_next(P, way, value); }
RT_COLD void rt_replayed_cold(Parser *P) { rt_replayed(P); }
RT_COLD int32_t rt_stood_cold(Parser *P, int32_t u, int32_t segment) { return rt_stood(P, u, segment); }
RT_COLD void rt_undeferred_cold(Parser *P, int32_t u) { rt_undeferred(P, u); }
RT_COLD bool rt_retry_cold(Parser *P, int32_t segment) { return rt_retry(P, segment); }
RT_COLD List *list_add_cold(Parser *P, List *list, Val value) { return list_add(P, list, value); }
RT_COLD Val val_items_cold(Parser *P, List *list) { return val_items(P, list); }
RT_COLD bool rt_starts_cold(Parser *P, int32_t at, const char *literal, int32_t size) { return rt_starts(P, at, literal, size); }
RT_COLD int32_t rt_agree_cold(Parser *P, int32_t at, const char *literal, int32_t size) { return rt_agree(P, at, literal, size); }
#endif

/* What a host gives the driver, beside the functions the parser calls. */
void host_begin(Parser *P, const char *answers, const char *throwOn);
void host_render(Parser *P, Val value);
void host_end(Parser *P);
