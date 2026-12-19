using Nuke.Common;

namespace Kx.Build;

internal sealed class Build : NukeBuild
{
    [Parameter("Project keys to verify locally, including affected dependents. Defaults to all projects.")]
    private string[] Projects { get; } = [];

    public static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT", "1");
        Environment.SetEnvironmentVariable("DOTNET_NOLOGO", "1");
        // Git appends its own arguments and supplies outgoing refs on stdin.
        if (args is ["hook", var name, ..])
        {
            try
            {
                GitHooks.Run(name);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"{name} failed: {error.Message}");
                return 1;
            }
        }

        Environment.SetEnvironmentVariable("NUKE_TELEMETRY_OPTOUT", "1");
        return Execute<Build>(build => build.Verify);
    }

#pragma warning disable CA1822 // NUKE discovers target properties on the build instance.
    private Target InstallHooks => _ => _.Executes(GitHooks.Install);
    private Target SelectProjects => _ => _.Executes(Pipeline.SelectProjects);
    private Target CheckTooling => _ => _.Executes(Pipeline.CheckTooling);
    private Target CheckProject => _ => _.Executes(Pipeline.CheckProject);
    private Target Consume => _ => _.Executes(() => Packages.Consume(Pipeline.Package, Pipeline.Version));

    /// <summary>Runs the same package rehearsal as CI and installs each candidate locally.</summary>
    private Target Verify => _ => _
        .Executes(() => Pipeline.Verify(Projects));

    private Target LintWorkflows => _ => _.Executes(Checks.LintWorkflows);
    private Target ScanHistory => _ => _.Executes(Checks.ScanHistory);
    private Target MonitorMacOS => _ => _.Executes(MacOS.Monitor);
    private Target CleanupMacOS => _ => _.Executes(MacOS.Cleanup);
    private Target RequireArtifact => _ => _.Executes(Actions.RequireArtifact);
    private Target VerifyParent => _ => _.Executes(MacOS.VerifyParent);

    private Target ForwardTag => _ => _.Executes(ReleaseTags.Forward);
    private Target PrepareTag => _ => _.Executes(ReleaseTags.Prepare);
    private Target VerifyTag => _ => _.Executes(ReleaseTags.Verify);
    private Target RecheckTag => _ => _.Executes(ReleaseTags.Recheck);
    private Target VerifyRelease => _ => _
        .DependsOn(VerifyTag)
        .Executes(Pipeline.VerifyRelease);
    private Target PushPackage => _ => _.Executes(Pipeline.PushPackage);
    private Target DownloadPackage => _ => _.Executes(() => Pipeline.Download(readback: false));
    private Target ConsumePublic => _ => _.Executes(Pipeline.ConsumePublic);
    private Target Readback => _ => _
        .Executes(() => Pipeline.Download(readback: true))
        .Executes(Pipeline.ConsumePublic);
    private Target CreateRelease => _ => _
        .DependsOn(VerifyTag)
        .Executes(ReleaseNotes.Create);
    private Target UpdateRelease => _ => _
        .DependsOn(RecheckTag)
        .Executes(ReleaseNotes.Update);
#pragma warning restore CA1822
}
