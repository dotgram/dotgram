using System;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Generation;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a test compilation is given to reference, while a test of the same process holds another copy of an assembly.
/// </summary>
/// <remarks>
/// Tests of DotGram.Tests.Slow load the published DotGram, and this build's anew, into contexts of their own; a list that
/// took them in named DotGram twice, and every compilation over it failed with CS1704, but only in a run that had loaded
/// them first, which the push tier never is.
/// </remarks>
public sealed class LoadedReferencesTests
{
	[Fact]
	public void A_copy_of_DotGram_in_a_context_of_its_own_is_not_referenced()
	{
		var directory = Directory.CreateTempSubdirectory("dotgram-loaded-references-");
		var copy      = Path.Combine(directory.FullName, "DotGram.dll");

		File.Copy(typeof(GramGenerator).Assembly.Location, copy);

		try
		{
			CollectibleContext.Run(
				nameof(LoadedReferencesTests),
				context =>
				{
					context.LoadFromAssemblyPath(copy);

					var named = LoadedAssemblies.Referable().GroupBy(static assembly => assembly.GetName().Name).Where(static group => group.Count() > 1);

					Assert.Empty(named.Select(static group => string.Join(", ", group.Select(static assembly => assembly.Location))));
				});
		}
		finally
		{
			// The copy is mapped until the unloaded context is collected; a file left behind in the temporary directory
			// harms nothing.
			try
			{
				directory.Delete(recursive: true);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}
	}
}
