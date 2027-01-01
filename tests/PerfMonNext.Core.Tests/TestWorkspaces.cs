using PerfMonNext.Core;

namespace PerfMonNext.Core.Tests;

internal static class TestWorkspaces
{
    /// <summary>The default workspace of versions up to 0.3.9: this computer and three counters.</summary>
    public static Workspace LocalOverview()
    {
        var workspace = WorkspaceFactory.CreateNew();
        workspace.Name = "Local overview";
        workspace.Machines.Add(new MachineTarget { Id = "local", Host = ".", DisplayName = "Local" });
        workspace.Counters.Add(WorkspaceFactory.Selection("*", "Processor", "% Processor Time", "_Total"));
        workspace.Counters.Add(WorkspaceFactory.Selection("*", "Memory", "Available MBytes", ""));
        workspace.Counters.Add(WorkspaceFactory.Selection("*", "System", "Processor Queue Length", ""));
        return workspace;
    }
}
