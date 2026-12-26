/* Threads asking one refusal for its sentence at once, built by run.sh under the thread sanitizer:
   the sentence is built by whichever asks first and published atomically, so all agree and none
   races. */

#include <pthread.h>
#include <stdio.h>
#include <string.h>

#include "dotgram.h"

enum { THREADS = 8 };

static const dotgram_internal_item items[] = { { "'a'", 3, 0 }, { "'b'", 3, 0 } };
static const dotgram_internal_set  sets[]  = { { items, 2 } };

static void *ask(void *match)
{
	const char *error   = dotgram_match_error(match);
	const char *message = dotgram_match_message(match);

	return (void *)(error != NULL && message != NULL && strcmp(message, "Expected 'a' or 'b' at 7.") == 0 ? message : NULL);
}

int main(void)
{
	int failures = 0;

	for (int round = 0; round < 200; round++)
	{
		static const int32_t said[]  = { 0 };
		dotgram_match       *match   = dotgram_internal_match_refused(dotgram_arena_new(), DOTGRAM_NO_MATCH, 7, sets, said, 1, "R");
		pthread_t            threads[THREADS];
		void                *answers[THREADS];

		for (int i = 0; i < THREADS; i++)
			pthread_create(&threads[i], NULL, ask, match);

		for (int i = 0; i < THREADS; i++)
			pthread_join(threads[i], &answers[i]);

		/* One sentence for all: the same pointer, kept by the match. */
		for (int i = 0; i < THREADS; i++)
			if (answers[i] == NULL || answers[i] != (void *)dotgram_match_message(match))
				failures++;

		dotgram_match_free(match);
	}

	if (failures > 0)
	{
		fprintf(stderr, "%d answers differ\n", failures);
		return 1;
	}

	printf("the C runtime: a refusal asked by %d threads at once agrees\n", THREADS);

	return 0;
}
