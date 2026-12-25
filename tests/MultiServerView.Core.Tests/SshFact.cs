using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class SshFactAttribute : FactAttribute
{
    public SshFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("MSV_SSH_TEST_DIR") == null) Skip = "Needs a local SSH server, see docs/development.md.";
    }
}
