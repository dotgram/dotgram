/* The product runtime's UTF-8 alone, over texts the caller makes up: what its primitives, its check and
   its repair answer, for TargetRuntimeTests to hold to .NET's decoders.

     utf8 <batch>

   A batch is a count, then for each text its length in bytes and its bytes, little-endian. Of each
   text: C where the check says it stops being well-formed; D the decode step at every offset, a field
   each (the width, and after a colon the unit in hex where there is one: a half, for a character of four
   bytes, where it begins and two bytes into it); R the repaired
   copy in hex; M where each character of the copy begins, in the text's bytes. A line "." ends the text. */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "dotgram.h"

int main(int argc, char **argv)
{
	if (argc != 2)
		return 2;

	FILE *file = fopen(argv[1], "rb");

	if (file == NULL)
		return 2;

	fseek(file, 0, SEEK_END);

	long           size  = ftell(file);
	unsigned char *batch = malloc((size_t)size);

	fseek(file, 0, SEEK_SET);

	if (batch == NULL || fread(batch, 1, (size_t)size, file) != (size_t)size)
		return 2;

	fclose(file);

	int32_t        count;
	unsigned char *at = batch + 4;

	memcpy(&count, batch, 4);

	for (int32_t i = 0; i < count; i++)
	{
		int32_t length;

		memcpy(&length, at, 4);
		at += 4;

		/* Each text in a block of its own length, so that the sanitizer sees a read past it. */
		char *text = malloc((size_t)(length > 0 ? length : 1));

		if (text == NULL)
			return 3;

		memcpy(text, at, (size_t)length);
		at += length;

		printf("C %zu\nD", dotgram_utf8_check(text, (size_t)length));

		for (size_t offset = 0; offset < (size_t)length; offset++)
		{
			uint32_t unit  = 0;
			uint32_t width = dotgram_utf8_step(text, (size_t)length, offset, &unit);

			if (width >= 1)
				printf(" %u:%x", (unsigned)width, (unsigned)unit);
			else
				printf(" %u", (unsigned)width);
		}

		dotgram_arena   *arena = dotgram_arena_new();
		dotgram_repaired repaired;

		if (arena == NULL || !dotgram_utf8_repair(arena, text, (size_t)length, &repaired))
			return 3;

		printf("\nR ");

		for (size_t j = 0; j < repaired.text.length; j++)
			printf("%02x", (unsigned char)repaired.text.bytes[j]);

		printf("\nM");

		for (size_t j = 0; j < repaired.text.length; j += dotgram_utf8_width(repaired.text.bytes[j]))
			printf(" %zu", dotgram_repaired_offset(&repaired, j));

		printf("\n.\n");

		dotgram_arena_free(arena);
		free(text);
	}

	free(batch);

	return 0;
}
