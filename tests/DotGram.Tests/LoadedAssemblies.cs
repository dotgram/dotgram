using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DotGram;

/// <summary>
/// The assemblies a test compilation may reference: those this process has loaded into its default context, from a file.
/// </summary>
/// <remarks>
/// Not those of other contexts: a test of the same process may load another copy of an assembly into a context of its own
/// (DotGram.Tests.Slow loads the published DotGram, and this build's anew), and two references of one simple name are an
/// error (CS1704) in every compilation over them. The .NET Framework, which the Visual Studio tests run on, has no load
/// contexts: there it is the domain's.
/// </remarks>
static class LoadedAssemblies
{
	public static IEnumerable<Assembly> Referable()
	{
#if NETFRAMEWORK
		var loaded = AppDomain.CurrentDomain.GetAssemblies();
#else
		var loaded = System.Runtime.Loader.AssemblyLoadContext.Default.Assemblies;
#endif

		return loaded.Where(static assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location));
	}
}
