using StateScope.Core;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.58A: 別の PC のエージェントの版がホストと違うときの注意(2 台構成の関門で、VM の替え忘れに気づくため)。</summary>
public class AgentVersionTests
{
    [Fact]
    public void Same_version_has_no_warning_and_others_name_both_versions()
    {
        Assert.Null(Runner.AgentVersionWarning("vm", AppInfo.Version));
        var w = Runner.AgentVersionWarning("vm", "1.45A");
        Assert.Equal($"agent vm: warning: the agent runs 1.45A, this host is {AppInfo.Version} (results may not reflect this version; update the agent)", w);
        Assert.Contains("an unknown version", Runner.AgentVersionWarning("vm", null));
    }
}
