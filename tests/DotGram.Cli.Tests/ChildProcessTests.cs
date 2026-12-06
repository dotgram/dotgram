using System;
using System.Diagnostics;

using Xunit;

namespace DotGram.Cli.Tests;

/// <summary>
/// Tests that end the MSBuild processes the tool is waiting for. They end every one, so no other test
/// runs beside them.
/// </summary>
[CollectionDefinition("MSBuild children", DisableParallelization = true)]
public sealed class MSBuildChildren
{
}

[Collection("MSBuild children")]
public sealed class ChildProcessTests
{
	/// <summary>
	/// A build the tool waits for does not outlive it: ending the tool's children ends MSBuild and what
	/// the project's target started under it, and the run is a failure, not a hang.
	/// </summary>
	[Fact]
	public async Task Stopping_the_tool_ends_the_build_it_waits_for_and_what_that_started()
	{
		Tool.RequireProjects();

		using var scratch = new Scratch();

		scratch.Write("p/A.cs", "class A { }");

		var project = scratch.Write("p/p.csproj", """
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <TargetFramework>net10.0</TargetFramework>
			  </PropertyGroup>
			  <Target Name="Hang" BeforeTargets="CoreCompile">
			    <MakeDir Directories="$(MSBuildProjectDirectory)/obj" />
			    <Exec Condition="!$([MSBuild]::IsOSPlatform('Windows'))" Command="echo %24%24 &gt; '$(MSBuildProjectDirectory)/obj/started'; sleep 120" />
			    <Exec Condition="$([MSBuild]::IsOSPlatform('Windows'))" Command="type nul &gt; &quot;$(MSBuildProjectDirectory)\obj\started&quot; &amp; ping -n 120 127.0.0.1 &gt; nul" />
			  </Target>
			</Project>
			""");

		Dotnet.Restore(project);

		// The target writes this file as it starts: off Windows, with the process id of the shell that then sleeps.
		var started = scratch.Path("p", "obj", "started");
		var run     = Task.Run(() => Tool.Run(scratch.Root, "generate", project, "-o", scratch.Path("out")), TestContext.Current.CancellationToken);

		Assert.True(SpinWait.SpinUntil(() => File.Exists(started), TimeSpan.FromSeconds(120)), "the target did not start");

		ToolRun result;

		try
		{
			MSBuild.StopRunning();

			result = await run.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
		}
		finally
		{
			// The tool's process is this one, and the tests after this one run the tool again.
			MSBuild.ResumeRunning();
		}

		Assert.Equal(ExitCode.Failure, result.Exit);
		Assert.Equal(0, MSBuild.RunningCount);
		Assert.False(Directory.Exists(scratch.Path("out")));

		if (!OperatingSystem.IsWindows())
		{
			var pid = int.Parse(File.ReadAllText(started).Trim(), System.Globalization.CultureInfo.InvariantCulture);

			Assert.True(SpinWait.SpinUntil(() => !Exists(pid), TimeSpan.FromSeconds(20)), $"process {pid} started by the build is still running");
		}

		static bool Exists(int pid)
		{
			try
			{
				using var process = Process.GetProcessById(pid);

				return !process.HasExited;
			}
			catch (ArgumentException)
			{
				return false;
			}
		}
	}

	/// <summary>
	/// After a stop the tool starts no MSBuild: the tool asks MSBuild several things one after another, and a stop that
	/// lands between two of them, finding nothing running, still ends the run rather than only the call it would have found.
	/// </summary>
	[Fact]
	public void A_stopped_tool_starts_no_build()
	{
		Tool.RequireProjects();

		using var scratch = new Scratch();

		scratch.Write("p/A.cs", "class A { }");

		var project = scratch.Write("p/p.csproj", """
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <TargetFramework>net10.0</TargetFramework>
			  </PropertyGroup>
			</Project>
			""");

		ToolRun result;

		MSBuild.StopRunning();

		try
		{
			result = Tool.Run(scratch.Root, "generate", project, "-o", scratch.Path("out"));
		}
		finally
		{
			MSBuild.ResumeRunning();
		}

		Assert.Equal(ExitCode.Failure, result.Exit);
		Assert.Contains("the tool was stopped", result.Error, StringComparison.Ordinal);
		Assert.Equal(0, MSBuild.RunningCount);
		Assert.False(Directory.Exists(scratch.Path("out")));
	}
}
